using Rovo.Models;
using Rovo.Services;

namespace Rovo.Tests;

public sealed class WindowsFactAttribute : FactAttribute
{
    public WindowsFactAttribute()
    {
        if (!OperatingSystem.IsWindows()) Skip = "Requires Windows and the real Robocopy executable.";
    }
}

public sealed class RobocopyIntegrationTests
{
    [WindowsFact]
    public async Task CopiesUnicodePathsUpdatesFilesAndPreservesDestinationOnlyFiles()
    {
        using var folders = new TestFolders();
        var source = Directory.CreateDirectory(Path.Combine(folders.Source, "资料 & files")).FullName;
        Directory.CreateDirectory(Path.Combine(source, "empty"));
        Directory.CreateDirectory(folders.Destination);
        File.WriteAllText(Path.Combine(source, "hello.txt"), "new content with a different size");
        File.WriteAllText(Path.Combine(source, "中文 日本語 & report.txt"), "Unicode filename content");
        File.WriteAllText(Path.Combine(folders.Destination, "hello.txt"), "old");
        File.WriteAllText(Path.Combine(folders.Destination, "keep.txt"), "keep");
        var output = new CollectedOutput();
        var progress = new CollectedProgress();
        var result = await new RobocopyService().RunAsync(
            new(source, folders.Destination), output, progress, CancellationToken.None);
        Assert.True(result.ExitCode is >= 0 and < 8);
        Assert.Equal("new content with a different size", File.ReadAllText(Path.Combine(folders.Destination, "hello.txt")));
        Assert.True(File.Exists(Path.Combine(folders.Destination, "keep.txt")));
        Assert.Equal("Unicode filename content", File.ReadAllText(Path.Combine(folders.Destination, "中文 日本語 & report.txt")));
        Assert.True(Directory.Exists(Path.Combine(folders.Destination, "empty")));
        Assert.NotEmpty(output.Lines);
        // The live counters are read from the same rows the summary is built from,
        // so they must agree once the run has finished.
        Assert.NotNull(result.Summary);
        Assert.True(result.Summary.FilesCopied > 0);
        Assert.Equal(result.Summary.BytesCopied, progress.BytesDone);
        Assert.Equal(result.Summary.FilesCopied, progress.FilesDone);
    }

    [WindowsFact]
    public async Task PreviewReportsTotalsWithoutTouchingTheDestination()
    {
        using var folders = new TestFolders();
        File.WriteAllText(Path.Combine(folders.Source, "one.txt"), new string('a', 1500));
        File.WriteAllText(Path.Combine(folders.Source, "two.txt"), new string('b', 2500));
        var output = new CollectedOutput();
        var result = await new RobocopyService().RunAsync(
            new(folders.Source, folders.Destination, ListOnly: true), output, new NoProgress(), CancellationToken.None);

        Assert.NotNull(result.Summary);
        Assert.Equal(2, result.Summary.FilesCopied);
        Assert.Equal(4000, result.Summary.BytesCopied);
        Assert.True(result.Summary.HasWork);
        Assert.NotEmpty(output.Lines);
        // A list-only run must not create, change, or delete anything.
        Assert.False(Directory.Exists(folders.Destination));
    }

    [WindowsFact]
    public async Task CompactLogHidesFileRowsButStillCountsThem()
    {
        using var folders = new TestFolders();
        File.WriteAllText(Path.Combine(folders.Source, "one.txt"), new string('a', 1500));
        File.WriteAllText(Path.Combine(folders.Source, "two.txt"), new string('b', 2500));
        var output = new CollectedOutput();
        var progress = new CollectedProgress();
        var result = await new RobocopyService().RunAsync(
            new(folders.Source, folders.Destination, CompactLog: true), output, progress, CancellationToken.None);

        Assert.NotNull(result.Summary);
        Assert.Equal(2, result.Summary.FilesCopied);
        // Per-file rows stay out of the log ...
        Assert.DoesNotContain(output.Lines, RobocopyOutputParser.IsFileRow);
        // ... but progress is still measured from them, and the summary row survives
        // the filter. Byte counts are not localized, so they identify it in any locale.
        Assert.Equal(2, progress.FilesDone);
        Assert.Equal(4000, progress.BytesDone);
        Assert.Contains(output.Lines, line => line.Contains("4000", StringComparison.Ordinal));
    }

    [WindowsFact]
    public async Task SubfolderModesControlEmptyAndPopulatedDirectories()
    {
        using var folders = new TestFolders();
        Directory.CreateDirectory(Path.Combine(folders.Source, "empty"));
        var populated = Directory.CreateDirectory(Path.Combine(folders.Source, "populated")).FullName;
        File.WriteAllText(Path.Combine(populated, "child.txt"), "child");
        File.WriteAllText(Path.Combine(folders.Source, "root.txt"), "root");
        foreach (var mode in Enum.GetValues<SubfolderMode>())
        {
            var destination = folders.Destination + mode;
            var result = await new RobocopyService().RunAsync(
                new(folders.Source, destination, mode), new CollectedOutput(), new NoProgress(), CancellationToken.None);
            Assert.True(result.ExitCode is >= 0 and < 8);
            Assert.True(File.Exists(Path.Combine(destination, "root.txt")));
            Assert.Equal(mode != SubfolderMode.None, File.Exists(Path.Combine(destination, "populated", "child.txt")));
            Assert.Equal(mode == SubfolderMode.All, Directory.Exists(Path.Combine(destination, "empty")));
        }
    }

    [WindowsFact]
    public async Task LockedFileWithNoRetriesReportsFailureThenRecovers()
    {
        using var folders = new TestFolders();
        var lockedPath = Path.Combine(folders.Source, "locked.txt");
        File.WriteAllText(lockedPath, "locked content");
        var service = new RobocopyService();
        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            var output = new CollectedOutput();
            var result = await service.RunAsync(
                new(folders.Source, folders.Destination, Retries: 0, RetryDelaySeconds: 0),
                output, new NoProgress(), timeout.Token);
            Assert.Equal(CopyOutcome.Failed, result.Outcome);
            Assert.True(result.ExitCode >= 8);
            Assert.NotEmpty(output.Lines);
            // The failure is reported both as a summary count and as a readable line.
            Assert.NotNull(result.Summary);
            Assert.Equal(1, result.Summary.FilesFailed);
            Assert.Contains(result.Summary.Failures, failure => failure.Contains("locked.txt", StringComparison.Ordinal));
        }
        var next = await service.RunAsync(
            new(folders.Source, folders.Destination), new CollectedOutput(), new NoProgress(), timeout.Token);
        Assert.True(next.ExitCode is >= 0 and < 8);
        Assert.Equal("locked content", File.ReadAllText(Path.Combine(folders.Destination, "locked.txt")));
    }

    [WindowsFact]
    public async Task PreCanceledRequestDoesNotCreateDestination()
    {
        using var folders = new TestFolders();
        File.WriteAllText(Path.Combine(folders.Source, "file.txt"), "content");
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        var output = new CollectedOutput();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RobocopyService().RunAsync(
            new(folders.Source, folders.Destination), output, new NoProgress(), cancellation.Token));
        Assert.False(Directory.Exists(folders.Destination));
        Assert.Empty(output.Lines);
    }

    [WindowsFact]
    public async Task CanCancelDuringRetryThenRunAgain()
    {
        using var folders = new TestFolders();
        var lockedPath = Path.Combine(folders.Source, "locked.txt");
        File.WriteAllText(lockedPath, "locked content");
        var service = new RobocopyService();
        using (var locked = new FileStream(lockedPath, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        using (var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(2)))
        {
            var result = await service.RunAsync(
                new(folders.Source, folders.Destination, Retries: 100, RetryDelaySeconds: 2),
                new CollectedOutput(), new NoProgress(), cancellation.Token).WaitAsync(TimeSpan.FromSeconds(15));
            Assert.Equal(CopyOutcome.Canceled, result.Outcome);
        }
        var next = await service.RunAsync(
            new(folders.Source, folders.Destination), new CollectedOutput(), new NoProgress(), CancellationToken.None);
        Assert.True(next.ExitCode is >= 0 and < 8);
        Assert.Equal("locked content", File.ReadAllText(Path.Combine(folders.Destination, "locked.txt")));
    }

    [WindowsFact]
    public async Task CopiesASingleFileKeepingItsName()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, new string('r', 1234));
        File.WriteAllText(Path.Combine(folders.Source, "other.txt"), "must not be copied");
        var progress = new CollectedProgress();
        var result = await new RobocopyService().RunAsync(
            new(file, folders.Destination), new CollectedOutput(), progress, CancellationToken.None);

        Assert.True(result.ExitCode is >= 0 and < 8);
        Assert.Equal(new string('r', 1234), File.ReadAllText(Path.Combine(folders.Destination, "report.txt")));
        Assert.False(File.Exists(Path.Combine(folders.Destination, "other.txt")));
        Assert.NotNull(result.Summary);
        Assert.Equal(1, result.Summary.FilesCopied);
        Assert.Equal(1234, result.Summary.BytesCopied);
        Assert.Equal(1, progress.FilesDone);
    }

    [WindowsFact]
    public async Task SingleFileSourceDoesNotPickUpTheSameNameFromSubfolders()
    {
        using var folders = new TestFolders();
        var nested = Directory.CreateDirectory(Path.Combine(folders.Source, "nested")).FullName;
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "top level");
        File.WriteAllText(Path.Combine(nested, "report.txt"), "nested copy");

        var result = await new RobocopyService().RunAsync(
            new(file, folders.Destination), new CollectedOutput(), new NoProgress(), CancellationToken.None);

        Assert.True(result.ExitCode is >= 0 and < 8);
        Assert.Equal("top level", File.ReadAllText(Path.Combine(folders.Destination, "report.txt")));
        // Omitting /E and /S is what keeps the nested file out.
        Assert.False(File.Exists(Path.Combine(folders.Destination, "nested", "report.txt")));
        Assert.NotNull(result.Summary);
        Assert.Equal(1, result.Summary.FilesCopied);
    }

    [WindowsFact]
    public async Task MoveRemovesTheSourceTreeAfterCopying()
    {
        using var folders = new TestFolders();
        var nested = Directory.CreateDirectory(Path.Combine(folders.Source, "nested")).FullName;
        File.WriteAllText(Path.Combine(folders.Source, "one.txt"), "one");
        File.WriteAllText(Path.Combine(nested, "two.txt"), "two");

        var result = await new RobocopyService().RunAsync(
            new(folders.Source, folders.Destination, Move: true),
            new CollectedOutput(), new NoProgress(), CancellationToken.None);

        Assert.True(result.ExitCode is >= 0 and < 8);
        Assert.Equal("one", File.ReadAllText(Path.Combine(folders.Destination, "one.txt")));
        Assert.Equal("two", File.ReadAllText(Path.Combine(folders.Destination, "nested", "two.txt")));
        // /MOVE removes the source directories too, so the source root itself is gone.
        Assert.False(Directory.Exists(folders.Source));
        Assert.NotNull(result.Summary);
        Assert.Equal(2, result.Summary.FilesCopied);
    }

    [WindowsFact]
    public async Task MoveOfASingleFileKeepsTheFolderHoldingIt()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "move-me.txt");
        File.WriteAllText(file, "move me");
        File.WriteAllText(Path.Combine(folders.Source, "stays.txt"), "stays");

        var result = await new RobocopyService().RunAsync(
            new(file, folders.Destination, Move: true),
            new CollectedOutput(), new NoProgress(), CancellationToken.None);

        Assert.True(result.ExitCode is >= 0 and < 8);
        Assert.Equal("move me", File.ReadAllText(Path.Combine(folders.Destination, "move-me.txt")));
        Assert.False(File.Exists(file));
        // /MOV is used for a file source, so the folder survives with its other file.
        Assert.True(Directory.Exists(folders.Source));
        Assert.Equal("stays", File.ReadAllText(Path.Combine(folders.Source, "stays.txt")));
    }

    [WindowsFact]
    public async Task PreviewingAMoveChangesNothing()
    {
        using var folders = new TestFolders();
        File.WriteAllText(Path.Combine(folders.Source, "one.txt"), "one");

        var result = await new RobocopyService().RunAsync(
            new(folders.Source, folders.Destination, ListOnly: true, Move: true),
            new CollectedOutput(), new NoProgress(), CancellationToken.None);

        Assert.NotNull(result.Summary);
        Assert.Equal(1, result.Summary.FilesCopied);
        Assert.True(File.Exists(Path.Combine(folders.Source, "one.txt")));
        Assert.False(Directory.Exists(folders.Destination));
    }

    private sealed class CollectedOutput : IProgress<string>
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<string> lines = new();
        public IReadOnlyCollection<string> Lines => lines;
        public void Report(string value) => lines.Enqueue(value);
    }

    private sealed class CollectedProgress : IProgress<CopyProgress>
    {
        private readonly object gate = new();
        private CopyProgress value;

        public int FilesDone { get { lock (gate) return value.FilesDone; } }
        public long BytesDone { get { lock (gate) return value.BytesDone; } }

        public void Report(CopyProgress progress)
        {
            lock (gate) value = progress;
        }
    }

    private sealed class NoProgress : IProgress<CopyProgress>
    {
        public void Report(CopyProgress value) { }
    }
}
