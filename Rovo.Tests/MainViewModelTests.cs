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

    private static MainViewModel Create(IRobocopyService service, TestFolders folders) => new(service)
    {
        Source = folders.Source,
        Destination = folders.Destination
    };

    private sealed class FakeService(Func<CopyRequest, IProgress<string>, CancellationToken, Task<CopyResult>> run) : IRobocopyService
    {
        public Task<CopyResult> RunAsync(CopyRequest request, IProgress<string> output, CancellationToken token) => run(request, output, token);
    }
}
