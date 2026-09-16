using Rovo.Models;
using Rovo.Services;
using Rovo.ViewModels;

namespace Rovo.Tests;

public sealed class MainViewModelTests
{
    [Theory]
    [InlineData(0, "没有需要复制的文件")]
    [InlineData(1, "复制完成")]
    [InlineData(3, "存在差异")]
    [InlineData(8, "复制失败")]
    public async Task ShowsOutcomeAndDrainsFinalOutput(int exitCode, string status)
    {
        using var folders = new TestFolders();
        var service = new FakeService((_, output, _) =>
        {
            output.Report("last output line");
            return Task.FromResult(CopyResult.FromExitCode(exitCode));
        });
        var vm = Create(service, folders);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Contains(status, vm.Status);
        Assert.Contains($"退出代码：{exitCode}", vm.Status);
        Assert.Equal("last output line", vm.Output);
        Assert.True(vm.IsIdle);
        Assert.True(vm.StartCommand.CanExecute(null));
        Assert.False(vm.CancelCommand.CanExecute(null));
    }

    [Fact]
    public async Task CancelsAndCanStartAnotherRun()
    {
        using var folders = new TestFolders();
        var calls = 0;
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new FakeService(async (_, _, token) =>
        {
            calls++;
            started.TrySetResult();
            if (calls == 1) await Task.Delay(Timeout.Infinite, token);
            return CopyResult.FromExitCode(1);
        });
        var vm = Create(service, folders);
        var running = vm.StartCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(vm.IsRunning);
        Assert.False(vm.StartCommand.CanExecute(null));
        // Even a direct programmatic duplicate invocation must not start a second process.
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        vm.CancelCommand.Execute(null);
        await running;
        Assert.Equal("已取消。", vm.Status);
        Assert.False(vm.IsRunning);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(2, calls);
        Assert.Contains("复制完成", vm.Status);
    }

    [Fact]
    public async Task ReportsServiceFailureAndRestoresControls()
    {
        using var folders = new TestFolders();
        var vm = Create(new FakeService((_, _, _) => throw new InvalidOperationException("Cannot launch Robocopy")), folders);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Contains("Cannot launch Robocopy", vm.Status);
        Assert.Equal(vm.Status, vm.Output);
        Assert.True(vm.IsIdle);
    }

    [Theory]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    [InlineData("9999999999999")]
    public async Task InvalidRetriesNeverInvokeService(string retries)
    {
        using var folders = new TestFolders();
        var vm = Create(new FakeService((_, _, _) => throw new Xunit.Sdk.XunitException("Should not run")), folders);
        vm.Retries = retries;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ValidationError);
        Assert.True(vm.IsIdle);
        Assert.DoesNotContain("Should not run", vm.Output);
    }

    [Fact]
    public async Task BoundsOutputAndClearsItForNextRun()
    {
        using var folders = new TestFolders();
        var calls = 0;
        var vm = Create(new FakeService((_, output, _) =>
        {
            if (++calls == 1)
                for (var i = 0; i < 15_000; i++) output.Report($"line {i}");
            else output.Report("next run");
            return Task.FromResult(CopyResult.FromExitCode(1));
        }), folders);
        await vm.StartCommand.ExecuteAsync(null);
        var lines = vm.Output.Split(Environment.NewLine);
        Assert.Equal(10_000, lines.Length);
        Assert.Equal("line 5000", lines[0]);
        Assert.Equal("line 14999", lines[^1]);
        Assert.Contains("较早日志", vm.OutputSummary);
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal("next run", vm.Output);
        Assert.Equal(0, vm.OutputRemovedCharacters);
        Assert.Equal(0, vm.OutputRemovedLines);
        Assert.DoesNotContain("已省略", vm.OutputSummary);
    }

    [Fact]
    public async Task CancelKeepsControlsBusyUntilServiceActuallyStops()
    {
        using var folders = new TestFolders();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource<CopyResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        CancellationToken capturedToken = default;
        var vm = Create(new FakeService((_, output, token) =>
        {
            capturedToken = token;
            output.Report("copy started");
            started.SetResult();
            return stopped.Task;
        }), folders);
        var run = vm.StartCommand.ExecuteAsync(null);
        await started.Task.WaitAsync(TimeSpan.FromSeconds(5));
        try
        {
            vm.CancelCommand.Execute(null);
            Assert.True(capturedToken.IsCancellationRequested);
            Assert.True(vm.IsRunning);
            Assert.True(vm.IsCancelling);
            Assert.False(vm.StartCommand.CanExecute(null));
            Assert.False(vm.CancelCommand.CanExecute(null));
            Assert.False(run.IsCompleted);
        }
        finally
        {
            stopped.TrySetResult(new CopyResult(1, CopyOutcome.Canceled));
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        Assert.True(vm.IsIdle);
        Assert.False(vm.IsCancelling);
        Assert.Contains("中断的文件可能不完整", vm.Status);
        Assert.Equal("copy started", vm.Output);
    }

    [Fact]
    public async Task InvalidFoldersKeepPreviousOutputAndRecoverForNextRun()
    {
        using var folders = new TestFolders();
        var calls = 0;
        var vm = Create(new FakeService((_, output, _) =>
        {
            calls++;
            output.Report("previous output");
            return Task.FromResult(CopyResult.FromExitCode(1));
        }), folders);
        await vm.StartCommand.ExecuteAsync(null);
        vm.Destination = folders.Source;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.NotNull(vm.ValidationError);
        Assert.True(vm.IsIdle);
        Assert.Equal(1, calls);
        Assert.Equal("previous output", vm.Output);
        vm.Destination = folders.Destination;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Null(vm.ValidationError);
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task OutputLimitAlsoAppliesAcrossMultipleUiFlushes()
    {
        using var folders = new TestFolders();
        var firstBatch = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var continueOutput = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create(new FakeService(async (_, output, _) =>
        {
            for (var i = 0; i < 8_000; i++) output.Report($"line {i}");
            firstBatch.SetResult();
            await continueOutput.Task;
            for (var i = 8_000; i < 16_000; i++) output.Report($"line {i}");
            return CopyResult.FromExitCode(1);
        }), folders);
        var run = vm.StartCommand.ExecuteAsync(null);
        await firstBatch.Task.WaitAsync(TimeSpan.FromSeconds(5));
        var removedCharacters = 0;
        try
        {
            vm.DrainOutput();
            Assert.Equal(8_000, vm.Output.Split(Environment.NewLine).Length);
            Assert.Equal(0, vm.OutputRemovedCharacters);
            removedCharacters = string.Join(Environment.NewLine,
                vm.Output.Split(Environment.NewLine).Take(6_000)).Length + Environment.NewLine.Length;
        }
        finally
        {
            continueOutput.TrySetResult();
            await run.WaitAsync(TimeSpan.FromSeconds(5));
        }
        var lines = vm.Output.Split(Environment.NewLine);
        Assert.Equal(10_000, lines.Length);
        Assert.Equal("line 6000", lines[0]);
        Assert.Equal("line 15999", lines[^1]);
        Assert.Equal(6_000, vm.OutputRemovedLines);
        Assert.Equal(removedCharacters, vm.OutputRemovedCharacters);
        Assert.Contains($"{6_000:N0} 行较早日志", vm.OutputSummary);
    }

    [Fact]
    public async Task PreviewTotalsBecomeTheProgressDenominatorForTheNextRun()
    {
        using var folders = new TestFolders();
        var totals = new CopySummary(3, 2, 1, 0, 1, 6000, 5000, 1000, 0, []);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create(new FakeService(
            async (request, _, _) =>
            {
                if (request.ListOnly) return CopyResult.FromExitCode(0, totals);
                await released.Task;
                return CopyResult.FromExitCode(1, totals);
            },
            (request, progress) =>
            {
                if (request.ListOnly) return;
                progress.Report(new CopyProgress(2500, 1));
                progressReported.TrySetResult();
            }), folders);

        await vm.PreviewCommand.ExecuteAsync(null);
        Assert.True(vm.HasSummary);
        Assert.Equal("试运行结果", vm.SummaryTitle);
        Assert.Contains("将复制 2 个文件", vm.SummaryText);

        var running = vm.StartCommand.ExecuteAsync(null);
        await progressReported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.DrainOutput();
        Assert.False(vm.IsProgressIndeterminate);
        Assert.Equal(50d, vm.ProgressValue, 1);
        Assert.Equal("50%", vm.ProgressPercentText);
        Assert.Contains("2.4 KB / 4.9 KB", vm.ProgressText);
        Assert.Contains("1/2 个文件", vm.ProgressText);

        released.TrySetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal("本次结果", vm.SummaryTitle);
        Assert.Contains("已复制 2 个文件", vm.SummaryText);
    }

    [Fact]
    public async Task WithoutAPreviewProgressStaysIndeterminate()
    {
        using var folders = new TestFolders();
        var totals = new CopySummary(3, 1, 2, 0, 0, 6000, 5000, 1000, 0, []);
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var progressReported = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var vm = Create(new FakeService(
            async (_, _, _) =>
            {
                await released.Task;
                return CopyResult.FromExitCode(1, totals);
            },
            (_, progress) =>
            {
                progress.Report(new CopyProgress(2500, 1));
                progressReported.TrySetResult();
            }), folders);

        var running = vm.StartCommand.ExecuteAsync(null);
        await progressReported.Task.WaitAsync(TimeSpan.FromSeconds(5));
        vm.DrainOutput();
        Assert.True(vm.IsProgressIndeterminate);
        // No total means no figure, so the bar cannot imply a percentage it does not know.
        Assert.Equal("", vm.ProgressPercentText);
        Assert.Contains("已复制 2.4 KB", vm.ProgressText);

        released.TrySetResult();
        await running.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(vm.IsProgressIndeterminate);
    }

    [Fact]
    public async Task EditingAnInputDropsThePreviewAndItsTotals()
    {
        using var folders = new TestFolders();
        var totals = new CopySummary(3, 2, 1, 0, 1, 6000, 5000, 1000, 0, []);
        var vm = Create(new FakeService((_, _, _) => Task.FromResult(CopyResult.FromExitCode(0, totals))), folders);

        await vm.PreviewCommand.ExecuteAsync(null);
        Assert.True(vm.HasSummary);

        // Editing an input drops the preview, because its totals no longer describe
        // the copy that would run.
        vm.Source = folders.Source + "-elsewhere";
        Assert.False(vm.HasSummary);

        // A finished run's summary is a result, not a preview, so it stays.
        vm.Source = folders.Source;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal("本次结果", vm.SummaryTitle);
        vm.Source = folders.Source + "-elsewhere";
        Assert.True(vm.HasSummary);
    }

    [Fact]
    public async Task SurfacesParsedFailuresFromTheSummary()
    {
        using var folders = new TestFolders();
        var totals = new CopySummary(3, 2, 0, 1, 0, 6000, 3000, 0, 3000,
            ["ERROR 32 (0x00000020) Copying File D:\\src\\sub\\b.txt"]);
        var vm = Create(new FakeService((_, _, _) => Task.FromResult(CopyResult.FromExitCode(8, totals))), folders);

        await vm.StartCommand.ExecuteAsync(null);
        Assert.True(vm.HasFailures);
        Assert.Single(vm.Failures);
        Assert.Contains("ERROR 32", vm.Failures[0]);
        Assert.Contains("失败 1 个", vm.SummaryText);
    }

    [Fact]
    public async Task AMoveIsConfirmedBeforeItRunsAndCanBeDeclined()
    {
        using var folders = new TestFolders();
        var calls = 0;
        var vm = Create(new FakeService((_, _, _) =>
        {
            calls++;
            return Task.FromResult(CopyResult.FromExitCode(1));
        }), folders);

        string? prompt = null;
        vm.ConfirmDestructiveAction = message => { prompt = message; return false; };
        vm.MoveFiles = true;
        await vm.StartCommand.ExecuteAsync(null);

        Assert.NotNull(prompt);
        Assert.Contains("删除源文件", prompt);
        Assert.Equal(0, calls);
        Assert.True(vm.IsIdle);
        Assert.Contains("已取消移动", vm.Status);

        vm.ConfirmDestructiveAction = _ => true;
        await vm.StartCommand.ExecuteAsync(null);
        Assert.Equal(1, calls);
        Assert.Contains("移动完成", vm.Status);
    }

    [Fact]
    public async Task APlainCopyIsNeverConfirmed()
    {
        using var folders = new TestFolders();
        var asked = false;
        var vm = Create(new FakeService((_, _, _) => Task.FromResult(CopyResult.FromExitCode(1))), folders);
        vm.ConfirmDestructiveAction = _ => { asked = true; return true; };

        await vm.StartCommand.ExecuteAsync(null);

        Assert.False(asked);
        Assert.Contains("复制完成", vm.Status);
    }

    [Fact]
    public async Task APreviewOfAMoveIsNotConfirmed()
    {
        using var folders = new TestFolders();
        var asked = false;
        var totals = new CopySummary(1, 1, 0, 0, 0, 10, 10, 0, 0, []);
        var vm = Create(new FakeService((_, _, _) => Task.FromResult(CopyResult.FromExitCode(0, totals))), folders);
        vm.ConfirmDestructiveAction = _ => { asked = true; return false; };
        vm.MoveFiles = true;

        await vm.PreviewCommand.ExecuteAsync(null);

        // A list-only run changes nothing, so it must not be gated behind a warning.
        Assert.False(asked);
        Assert.Contains("将移动 1 个文件", vm.SummaryText);
    }

    private static MainViewModel Create(IRobocopyService service, TestFolders folders) => new(service)
    {
        Source = folders.Source,
        Destination = folders.Destination
    };

    private sealed class FakeService : IRobocopyService
    {
        private readonly Func<CopyRequest, IProgress<string>, CancellationToken, Task<CopyResult>> run;
        private readonly Action<CopyRequest, IProgress<CopyProgress>>? reportProgress;

        public FakeService(
            Func<CopyRequest, IProgress<string>, CancellationToken, Task<CopyResult>> run,
            Action<CopyRequest, IProgress<CopyProgress>>? reportProgress = null)
        {
            this.run = run;
            this.reportProgress = reportProgress;
        }

        public Task<CopyResult> RunAsync(
            CopyRequest request, IProgress<string> output, IProgress<CopyProgress> progress, CancellationToken token)
        {
            reportProgress?.Invoke(request, progress);
            return run(request, output, token);
        }
    }
}
