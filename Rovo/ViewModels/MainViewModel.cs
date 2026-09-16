using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Rovo.Models;
using Rovo.Services;

namespace Rovo.ViewModels;

public partial class MainViewModel(IRobocopyService service) : ObservableObject
{
    private const int OutputLimit = 10_000;
    private readonly object outputLock = new();
    private readonly Queue<string> pendingOutput = new();
    private readonly Queue<string> visibleOutput = new();
    private readonly LatestProgress latestProgress = new();
    private readonly Stopwatch runClock = new();
    private long droppedLines;
    private CancellationTokenSource? runCancellation;

    // Totals from a completed preview of exactly the current inputs. They are the
    // only source of a progress denominator, so they are dropped whenever an input
    // that affects the copy changes.
    private CopyRequest? previewedRequest;
    private int previewFiles;
    private long previewBytes;
    private bool summaryIsPreview;
    // Copy whose progress can be measured against a preview total.
    private bool progressHasTotal;
    private bool previewRun;
    // Whether the run in flight was asked to move rather than copy.
    private bool runIsMove;

    // Set by the view. A move deletes source files, so the run is confirmed first;
    // only the view owns dialogs.
    public Func<string, bool>? ConfirmDestructiveAction { get; set; }

    private const string MoveConfirmation =
        "移动会在复制成功后删除源文件：\n\n" +
        "· 源为文件夹时，整个源文件夹及其内容都会被删除\n" +
        "· 不可撤销，删除的文件不进回收站\n" +
        "· 取消或中途失败时，已移动的文件不会回到原处\n\n" +
        "确定要继续吗？";

    [ObservableProperty] private string source = "";
    [ObservableProperty] private string destination = "";
    [ObservableProperty] private SubfolderMode subfolders = SubfolderMode.All;
    [ObservableProperty] private string retries = "2";
    [ObservableProperty] private string retryDelaySeconds = "2";
    [ObservableProperty] private string status = "选择源文件夹和目标文件夹，即可开始。";
    [ObservableProperty] private string output = "";
    [ObservableProperty] private string? validationError;
    [ObservableProperty] private string outputSummary = "本次日志 · 最多保留 10,000 行";
    [ObservableProperty] private bool compactLog;
    [ObservableProperty] private bool moveFiles;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private double progressValue;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(ProgressPercentText))]
    private bool isProgressIndeterminate;

    [ObservableProperty] private string progressText = "";

    // Blank while the total is unknown, so a running bar never shows a fake figure.
    public string ProgressPercentText =>
        IsProgressIndeterminate || ProgressValue <= 0
            ? ""
            : ProgressValue.ToString("0", CultureInfo.InvariantCulture) + "%";

    [ObservableProperty] private bool hasSummary;
    [ObservableProperty] private string summaryTitle = "";
    [ObservableProperty] private string summaryText = "";
    [ObservableProperty] private bool hasFailures;
    [ObservableProperty] private string failuresNote = "";

    public ObservableCollection<string> Failures { get; } = [];

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
    [NotifyCanExecuteChangedFor(nameof(PreviewCommand))]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool isRunning;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CancelCommand))]
    private bool isCancelling;

    public bool IsIdle => !IsRunning;

    // Describes the prefix removed by the current Output update, before bindings change.
    public int OutputRemovedCharacters { get; private set; }
    public int OutputRemovedLines { get; private set; }

    private bool CanStart() => !IsRunning;
    private bool CanCancel() => IsRunning && !IsCancelling;

    partial void OnSourceChanged(string value) => InvalidatePreview();
    partial void OnDestinationChanged(string value) => InvalidatePreview();
    partial void OnSubfoldersChanged(SubfolderMode value) => InvalidatePreview();
    partial void OnRetriesChanged(string value) => InvalidatePreview();
    partial void OnRetryDelaySecondsChanged(string value) => InvalidatePreview();

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsRunning) return;
        Status = "正在检查文件夹…";
        IsRunning = true;
        IsCancelling = false;
        using var cancellation = new CancellationTokenSource();
        runCancellation = cancellation;
        try
        {
            // Directory.Exists can block on unavailable UNC paths. Keep the UI responsive,
            // but retain ownership until validation finishes: cancel must never launch a copy later.
            var prepared = await PrepareAsync(cancellation.Token);
            if (prepared is null) return;
            var request = prepared with { CompactLog = CompactLog, Move = MoveFiles };
            if (request.Move && ConfirmDestructiveAction is { } confirm && !confirm(MoveConfirmation))
            {
                Status = "已取消移动，未做任何更改。";
                return;
            }

            progressHasTotal = previewedRequest is not null && previewedRequest == Normalize(request);
            previewRun = false;
            runIsMove = request.Move;
            ResetOutput();
            ClearResult();
            Status = runIsMove ? "正在移动…" : "正在复制…";
            ResetProgress();
            latestProgress.Reset();
            runClock.Restart();
            // Service validation and Process.Start also perform synchronous operating-system work.
            var result = await Task.Run(() => service.RunAsync(
                request, new OutputProgress(QueueOutput), latestProgress, cancellation.Token), cancellation.Token);
            runClock.Stop();
            ApplyResult(result);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Status = "已取消。";
        }
        catch (Exception ex)
        {
            Status = $"复制失败：{ex.Message}";
            QueueOutput(Status);
        }
        finally
        {
            DrainOutput();
            runClock.Stop();
            runCancellation = null;
            IsCancelling = false;
            IsRunning = false;
            ResetProgress();
        }
    }

    // Runs Robocopy with /L, so nothing is created, changed, or deleted, and keeps the
    // reported totals as the denominator for the next real run.
    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task PreviewAsync()
    {
        if (IsRunning) return;
        Status = "正在检查文件夹…";
        IsRunning = true;
        IsCancelling = false;
        using var cancellation = new CancellationTokenSource();
        runCancellation = cancellation;
        try
        {
            var prepared = await PrepareAsync(cancellation.Token);
            if (prepared is null) return;
            // A preview only lists, so it needs no confirmation even when moving.
            var request = prepared with { ListOnly = true, CompactLog = false, Move = MoveFiles };

            runIsMove = request.Move;
            ResetOutput();
            ClearResult();
            ResetPreview();
            progressHasTotal = false;
            previewRun = true;
            ResetProgress();
            latestProgress.Reset();
            runClock.Restart();
            Status = runIsMove ? "正在统计将要移动的文件…" : "正在统计将要复制的文件…";
            var result = await Task.Run(() => service.RunAsync(
                request, new OutputProgress(QueueOutput), latestProgress, cancellation.Token), cancellation.Token);
            runClock.Stop();
            DrainOutput();
            ApplyPreview(request, result.Summary);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            Status = "已取消。";
        }
        catch (Exception ex)
        {
            Status = $"试运行失败：{ex.Message}";
            QueueOutput(Status);
        }
        finally
        {
            DrainOutput();
            runClock.Stop();
            runCancellation = null;
            IsCancelling = false;
            IsRunning = false;
            ResetProgress();
        }
    }

    [RelayCommand(CanExecute = nameof(CanCancel))]
    private void Cancel()
    {
        if (!CanCancel()) return;
        IsCancelling = true;
        Status = "正在取消，请等待当前操作停止…";
        runCancellation?.Cancel();
    }

    // Validates the current inputs off the UI thread and returns the normalized
    // request, or null after publishing the reason it cannot run.
    private async Task<CopyRequest?> PrepareAsync(CancellationToken cancellationToken)
    {
        ValidationError = null;
        if (!int.TryParse(Retries, out var retryCount) || retryCount < 0 ||
            !int.TryParse(RetryDelaySeconds, out var delay) || delay < 0)
        {
            ValidationError = "重试次数和间隔必须是大于或等于 0 的整数。";
            return null;
        }

        var request = new CopyRequest(Source.Trim(), Destination.Trim(), Subfolders, retryCount, delay);
        var error = await Task.Run(() => CopyRequestValidator.Validate(request), cancellationToken);
        cancellationToken.ThrowIfCancellationRequested();
        if (error is not null)
        {
            ValidationError = error;
            Status = "请检查文件夹路径后重试。";
            return null;
        }

        return request with
        {
            Source = Path.GetFullPath(request.Source),
            Destination = Path.GetFullPath(request.Destination)
        };
    }

    // Moving or copying the same inputs transfers the same files, so the mode is not
    // part of the identity a preview total is matched against.
    private static CopyRequest Normalize(CopyRequest request) =>
        request with { ListOnly = false, CompactLog = false, Move = false };

    private void ApplyPreview(CopyRequest request, CopySummary? summary)
    {
        if (summary is null)
        {
            Status = "试运行完成，但未能读取 Robocopy 的统计结果。";
            return;
        }

        previewedRequest = Normalize(request);
        previewFiles = summary.FilesCopied;
        previewBytes = summary.BytesCopied;
        ApplySummary(summary, isPreview: true);
        var action = runIsMove ? "移动" : "复制";
        Status = summary.HasWork
            ? $"试运行完成：将{action} {Count(summary.FilesCopied)} 个文件，共 {ByteSize.Format(summary.BytesCopied)}。"
            : $"试运行完成：没有需要{action}的文件。";
    }

    private void ApplyResult(CopyResult result)
    {
        Status = result.Outcome switch
        {
            CopyOutcome.Completed when runIsMove => result.ExitCode == 0 ? "已完成，没有需要移动的文件。" : "移动完成。",
            CopyOutcome.Completed => result.ExitCode == 0 ? "已完成，没有需要复制的文件。" : "复制完成。",
            CopyOutcome.Attention when runIsMove => "移动完成，但存在差异，请查看日志。",
            CopyOutcome.Attention => "已完成，但存在差异，请查看日志。",
            CopyOutcome.Canceled when runIsMove => "已取消。已移动的文件不会回到原处，未移动的文件仍在源文件夹。",
            CopyOutcome.Canceled => "已取消。已复制的文件会保留，中断的文件可能不完整。",
            _ when runIsMove => "移动失败，请查看日志。",
            _ => "复制失败，请查看日志。"
        };
        if (result.ExitCode is { } code)
            Status += $" 退出代码：{code}。";
        if (result.Summary is { } summary)
            ApplySummary(summary, isPreview: false);
    }

    private void ApplySummary(CopySummary summary, bool isPreview)
    {
        summaryIsPreview = isPreview;
        SummaryTitle = isPreview ? "试运行结果" : "本次结果";
        var action = runIsMove ? "移动" : "复制";
        var done = runIsMove ? "已移动" : "已复制";
        SummaryText = isPreview
            ? $"将{action} {Count(summary.FilesCopied)} 个文件 · {ByteSize.Format(summary.BytesCopied)} · 已是最新 {Count(summary.FilesSkipped)} 个 · 目标独有 {Count(summary.Extras)} 个"
            : $"{done} {Count(summary.FilesCopied)} 个文件 · {ByteSize.Format(summary.BytesCopied)} · 跳过 {Count(summary.FilesSkipped)} 个 · 失败 {Count(summary.FilesFailed)} 个";
        HasSummary = true;

        Failures.Clear();
        foreach (var failure in summary.Failures) Failures.Add(failure);
        HasFailures = Failures.Count > 0;
        FailuresNote = summary.FailuresTruncated ? "（仅显示前 200 项）" : "";
    }

    private void ClearResult()
    {
        HasSummary = false;
        SummaryTitle = "";
        SummaryText = "";
        HasFailures = false;
        FailuresNote = "";
        Failures.Clear();
    }

    private void ResetPreview()
    {
        previewedRequest = null;
        previewFiles = 0;
        previewBytes = 0;
    }

    // Editing anything that affects the copy makes previous totals meaningless.
    private void InvalidatePreview()
    {
        if (previewedRequest is null) return;
        ResetPreview();
        if (summaryIsPreview) ClearResult();
    }

    private void ResetOutput()
    {
        lock (outputLock)
        {
            pendingOutput.Clear();
            droppedLines = 0;
        }
        visibleOutput.Clear();
        OutputRemovedCharacters = 0;
        OutputRemovedLines = 0;
        Output = "";
        OutputSummary = "本次日志 · 最多保留 10,000 行";
    }

    private void ResetProgress()
    {
        ProgressValue = 0;
        IsProgressIndeterminate = false;
        ProgressText = "";
    }

    // Driven by the view's timer; reads the latest counter snapshot instead of
    // handling one UI notification per file.
    private void RefreshProgress()
    {
        if (!IsRunning)
        {
            if (ProgressText.Length > 0) ProgressText = "";
            return;
        }

        var done = latestProgress.Value;
        var elapsed = runClock.Elapsed;
        if (!progressHasTotal || previewBytes <= 0)
        {
            IsProgressIndeterminate = true;
            ProgressValue = 0;
            ProgressText = done.FilesDone > 0
                ? $"{(previewRun ? "已统计" : "已复制")} {ByteSize.Format(done.BytesDone)} · {Count(done.FilesDone)} 个文件"
                : "";
            return;
        }

        // A source that grows mid-run can push the total past the preview estimate.
        var fraction = Math.Clamp((double)done.BytesDone / previewBytes, 0, 1);
        IsProgressIndeterminate = false;
        ProgressValue = fraction * 100;

        var text = $"{ByteSize.Format(done.BytesDone)} / {ByteSize.Format(previewBytes)} · {Count(done.FilesDone)}/{Count(previewFiles)} 个文件";
        var seconds = elapsed.TotalSeconds;
        if (seconds >= 1 && done.BytesDone > 0)
        {
            var perSecond = done.BytesDone / seconds;
            text += $" · {ByteSize.Format((long)perSecond)}/s";
            var remaining = previewBytes - done.BytesDone;
            if (remaining > 0 && perSecond > 0)
                text += $" · 剩余 {FormatDuration(TimeSpan.FromSeconds(remaining / perSecond))}";
        }
        ProgressText = text;
    }

    private static string Count(int value) => value.ToString("N0", CultureInfo.InvariantCulture);

    private static string FormatDuration(TimeSpan value) =>
        value.TotalHours >= 1
            ? value.ToString(@"h\:mm\:ss", CultureInfo.InvariantCulture)
            : value.ToString(@"m\:ss", CultureInfo.InvariantCulture);

    private void QueueOutput(string line)
    {
        lock (outputLock)
        {
            pendingOutput.Enqueue(line);
            if (pendingOutput.Count > OutputLimit)
            {
                pendingOutput.Dequeue();
                droppedLines++;
            }
        }
    }

    // Called on the UI thread by the view timer; producer threads never touch bindings.
    public void DrainOutput()
    {
        string[] batch;
        lock (outputLock)
        {
            if (pendingOutput.Count == 0)
            {
                RefreshProgress();
                return;
            }
            // Take one bounded snapshot; continuous producers cannot keep the UI in this loop.
            batch = pendingOutput.ToArray();
            pendingOutput.Clear();
        }
        var removed = 0;
        var removedCharacters = 0;
        foreach (var line in batch)
        {
            visibleOutput.Enqueue(line);
            if (visibleOutput.Count > OutputLimit)
            {
                removedCharacters += visibleOutput.Dequeue().Length + Environment.NewLine.Length;
                removed++;
            }
        }
        long dropped;
        lock (outputLock)
        {
            droppedLines += removed;
            dropped = droppedLines;
        }
        OutputRemovedCharacters = removedCharacters;
        OutputRemovedLines = removed;
        Output = string.Join(Environment.NewLine, visibleOutput);
        OutputSummary = dropped == 0
            ? $"本次日志 · {visibleOutput.Count:N0} 行"
            : $"最近 {visibleOutput.Count:N0} 行 · 已省略 {dropped:N0} 行较早日志";
        RefreshProgress();
    }

    private sealed class OutputProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }

    // Stores only the newest snapshot. Deliberately not Progress<T>, which would
    // post one UI callback per file on a large tree.
    private sealed class LatestProgress : IProgress<CopyProgress>
    {
        private readonly object gate = new();
        private CopyProgress value;

        public CopyProgress Value
        {
            get { lock (gate) return value; }
        }

        public void Report(CopyProgress progress)
        {
            lock (gate) value = progress;
        }

        public void Reset()
        {
            lock (gate) value = CopyProgress.None;
        }
    }
}
