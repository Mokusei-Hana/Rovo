using Rovo.Models;
using Rovo.Services;

namespace Rovo.Tests;

public sealed class CopyBehaviorTests
{
    [Theory]
    [InlineData(SubfolderMode.None, null)]
    [InlineData(SubfolderMode.NonEmpty, "/S")]
    [InlineData(SubfolderMode.All, "/E")]
    public void ArgumentsPreservePathsAndOnlyEnableSupportedOptions(SubfolderMode mode, string? recursion)
    {
        var request = new CopyRequest(@"C:\source & files\", @"D:\目标 folder\", mode, 0, 3);
        var expected = new List<string> { request.Source, request.Destination };
        if (recursion is not null) expected.Add(recursion);
        expected.AddRange(["/R:0", "/W:3", "/XJ", "/NP", "/BYTES"]);
        Assert.Equal(expected, RobocopyArguments.Build(request));
    }

    [Fact]
    public void ListOnlyAddsThePreviewSwitchAndNothingElse()
    {
        var preview = RobocopyArguments.Build(new CopyRequest(@"C:\s", @"D:\d", ListOnly: true));
        var real = RobocopyArguments.Build(new CopyRequest(@"C:\s", @"D:\d"));
        Assert.Contains("/L", preview);
        Assert.DoesNotContain("/L", real);
        Assert.Equal(real, preview.Where(argument => argument != "/L"));
    }

    [Theory]
    [InlineData(0, CopyOutcome.Completed)]
    [InlineData(1, CopyOutcome.Completed)]
    [InlineData(2, CopyOutcome.Attention)]
    [InlineData(3, CopyOutcome.Attention)]
    [InlineData(4, CopyOutcome.Attention)]
    [InlineData(5, CopyOutcome.Attention)]
    [InlineData(6, CopyOutcome.Attention)]
    [InlineData(7, CopyOutcome.Attention)]
    [InlineData(8, CopyOutcome.Failed)]
    [InlineData(16, CopyOutcome.Failed)]
    [InlineData(-1, CopyOutcome.Failed)]
    public void ClassifiesRobocopyExitCodes(int code, CopyOutcome expected)
    {
        var result = CopyResult.FromExitCode(code);
        Assert.Equal(expected, result.Outcome);
        Assert.Equal(code, result.ExitCode);
    }

    [Fact]
    public void AcceptsMissingDestinationAndSiblingWithSamePrefix()
    {
        using var folders = new TestFolders();
        Assert.Null(CopyRequestValidator.Validate(new(folders.Source, folders.Destination)));
        Assert.Null(CopyRequestValidator.Validate(new(folders.Source, folders.Source + "-copy")));
    }

    [Fact]
    public void RejectsOverlappingPathsAsRovoPolicy()
    {
        using var folders = new TestFolders();
        foreach (var destination in new[] { folders.Source, folders.Source.ToUpperInvariant(), Path.Combine(folders.Source, "child"), folders.Root,
                     Path.Combine(folders.Source, "child", "..") })
        {
            var error = CopyRequestValidator.Validate(new(folders.Source, destination));
            Assert.Contains("为确保安全", error);
        }
    }

    [Fact]
    public void RejectsMissingSourceAndDestinationFile()
    {
        using var folders = new TestFolders();
        Assert.Contains("源文件夹", CopyRequestValidator.Validate(new(folders.Destination, folders.Source)));
        File.WriteAllText(folders.Destination, "existing file");
        Assert.Contains("目标路径是文件", CopyRequestValidator.Validate(new(folders.Source, folders.Destination)));
    }

    [Theory]
    [InlineData("")]
    [InlineData("relative/path")]
    [InlineData("/path/with\0null")]
    public void RejectsInvalidPaths(string source)
    {
        using var folders = new TestFolders();
        Assert.NotNull(CopyRequestValidator.Validate(new(source, folders.Destination)));
    }

    [Fact]
    public void RejectsInvalidOptions()
    {
        using var folders = new TestFolders();
        Assert.NotNull(CopyRequestValidator.Validate(new(folders.Source, folders.Destination, Retries: -1)));
        Assert.NotNull(CopyRequestValidator.Validate(new(folders.Source, folders.Destination, RetryDelaySeconds: -1)));
        Assert.NotNull(CopyRequestValidator.Validate(new(folders.Source, folders.Destination, (SubfolderMode)99)));
    }

    [Fact]
    public void ResolvesASingleFileSourceIntoItsFolderAndName()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "content");

        var (directory, filter) = CopySource.Resolve(file);

        Assert.Equal(folders.Source, directory);
        Assert.Equal("report.txt", filter);
    }

    [Fact]
    public void LeavesFolderSourcesAndUnknownPathsAlone()
    {
        using var folders = new TestFolders();
        Assert.Equal((folders.Source, null), CopySource.Resolve(folders.Source));

        var absent = Path.Combine(folders.Root, "absent");
        Assert.Equal((absent, null), CopySource.Resolve(absent));
    }

    [Fact]
    public void SingleFileSourceBecomesAFolderPlusFilterAndDropsRecursion()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "content");

        var arguments = RobocopyArguments.Build(new(file, folders.Destination, SubfolderMode.All, 0, 3));

        Assert.Equal(
            new[] { folders.Source, folders.Destination, "report.txt", "/R:0", "/W:3", "/XJ", "/NP", "/BYTES" },
            arguments);
        // /E or /S would also pick up any same-named file from every subdirectory.
        Assert.DoesNotContain("/E", arguments);
        Assert.DoesNotContain("/S", arguments);
    }

    [Fact]
    public void AcceptsASingleFileSourceAndRejectsCopyingItOntoItself()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "content");

        Assert.Null(CopyRequestValidator.Validate(new(file, folders.Destination)));
        Assert.Contains("已在目标文件夹", CopyRequestValidator.Validate(new(file, folders.Source)));
    }

    [Fact]
    public void AllowsAFileCopiedIntoASubfolderOfItsOwnFolder()
    {
        // Copying a folder into itself recurses; copying one file into a subfolder
        // of the folder holding it does not, because no recursion switch is passed.
        using var folders = new TestFolders();
        var child = Directory.CreateDirectory(Path.Combine(folders.Source, "child")).FullName;
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "content");

        Assert.Null(CopyRequestValidator.Validate(new(file, child)));
    }

    [Fact]
    public void MoveUsesMoveForAFolderAndMovForASingleFile()
    {
        using var folders = new TestFolders();
        var file = Path.Combine(folders.Source, "report.txt");
        File.WriteAllText(file, "content");

        var folderMove = RobocopyArguments.Build(new(folders.Source, folders.Destination, Move: true));
        Assert.Contains("/MOVE", folderMove);
        Assert.DoesNotContain("/MOV", folderMove);

        var fileMove = RobocopyArguments.Build(new(file, folders.Destination, Move: true));
        Assert.Contains("/MOV", fileMove);
        // /MOVE is free to remove the folder holding the file once that folder empties.
        Assert.DoesNotContain("/MOVE", fileMove);

        var copy = RobocopyArguments.Build(new(folders.Source, folders.Destination));
        Assert.DoesNotContain("/MOVE", copy);
        Assert.DoesNotContain("/MOV", copy);
    }
}
