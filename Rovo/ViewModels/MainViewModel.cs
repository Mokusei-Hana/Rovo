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
    private long droppedLines;
    private CancellationTokenSource? runCancellation;

    [ObservableProperty] private string source = "";
    [ObservableProperty] private string destination = "";
    [ObservableProperty] private SubfolderMode subfolders = SubfolderMode.All;
    [ObservableProperty] private string retries = "2";
    [ObservableProperty] private string retryDelaySeconds = "2";
    [ObservableProperty] private string status = "选择源文件夹和目标文件夹，即可开始。";
    [ObservableProperty] private string output = "";
    [ObservableProperty] private string? validationError;
    [ObservableProperty] private string outputSummary = "本次日志 · 最多保留 10,000 行";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(StartCommand))]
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

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task StartAsync()
    {
        if (IsRunning) return;
        ValidationError = null;
        if (!int.TryParse(Retries, out var retryCount) || retryCount < 0 ||
            !int.TryParse(RetryDelaySeconds, out var delay) || delay < 0)
        {
            ValidationError = "重试次数和间隔必须是大于或等于 0 的整数。";
            return;
        }

        var request = new CopyRequest(Source.Trim(), Destination.Trim(), Subfolders, retryCount, delay);
        IsRunning = true;
        IsCancelling = false;
        Status = "正在检查文件夹…";
        using var cancellation = new CancellationTokenSource();
        runCancellation = cancellation;
        try
        {
            // Directory.Exists can block on unavailable UNC paths. Keep the UI responsive,
            // but retain ownership until validation finishes: cancel must never launch a copy later.
            var error = await Task.Run(() => CopyRequestValidator.Validate(request), cancellation.Token);
            cancellation.Token.ThrowIfCancellationRequested();
            if (error is not null)
            {
                ValidationError = error;
                Status = "请检查文件夹路径后重试。";
                return;
            }

            request = request with { Source = Path.GetFullPath(request.Source), Destination = Path.GetFullPath(request.Destination) };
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
            Status = "正在复制…";
            // Service validation and Process.Start also perform synchronous operating-system work.
            var result = await Task.Run(() => service.RunAsync(request, new OutputProgress(QueueOutput), cancellation.Token), cancellation.Token);
            Status = result.Outcome switch
            {
                CopyOutcome.Completed => result.ExitCode == 0 ? "已完成，没有需要复制的文件。" : "复制完成。",
                CopyOutcome.Attention => "已完成，但存在差异，请查看日志。",
                CopyOutcome.Canceled => "已取消。已复制的文件会保留，中断的文件可能不完整。",
                _ => "复制失败，请查看日志。"
            };
            if (result.ExitCode is { } code)
                Status += $" 退出代码：{code}。";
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
            runCancellation = null;
            IsCancelling = false;
            IsRunning = false;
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
        var removed = 0;
        var removedCharacters = 0;
        lock (outputLock)
        {
            if (pendingOutput.Count == 0) return;
            // Take one bounded snapshot; continuous producers cannot keep the UI in this loop.
            batch = pendingOutput.ToArray();
            pendingOutput.Clear();
        }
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
    }

    private sealed class OutputProgress(Action<string> report) : IProgress<string>
    {
        public void Report(string value) => report(value);
    }
}
