using Rovo.Services;
using Rovo.ViewModels;

namespace Rovo.Tests;

// Fixtures are real Robocopy output. The English set was captured with the tool's
// message resources unavailable, the Chinese set on the same zh-CN host with them
// present. The parser must satisfy both, which is why none of it matches words.
public sealed class RobocopyOutputParserTests
{
    [Fact]
    public void ReadsPreviewTotalsFromAListOnlyRun()
    {
        var parser = Feed(
            "\t                   2\tD:\\src\\",
            "\t  *EXTRA File \t\t       5\textra.txt",
            "\t    New File  \t\t    2000\t中文文件.txt",
            "\t  New Dir          0\tD:\\src\\empty\\",
            "\t  New Dir          1\tD:\\src\\sub\\",
            "\t    New File  \t\t    3000\tb.txt",
            "               Total    Copied   Skipped  Mismatch    FAILED    Extras",
            "    Dirs :         3         2         1         0         0         0",
            "   Files :         3         2         1         0         0         1",
            "   Bytes :      6000      5000      1000         0         0         5",
            "   Times :   0:00:00   0:00:00                       0:00:00   0:00:00",
            "   Ended : 2026/09/16 18:36:20");

        var summary = parser.Build();

        Assert.NotNull(summary);
        Assert.Equal(2, summary.FilesCopied);
        Assert.Equal(1, summary.FilesSkipped);
        Assert.Equal(0, summary.FilesFailed);
        Assert.Equal(1, summary.Extras);
        Assert.Equal(5000, summary.BytesCopied);
        Assert.Equal(1000, summary.BytesSkipped);
        Assert.True(summary.HasWork);
    }

    [Fact]
    public void ReadsTotalsFromLocalizedOutput()
    {
        var parser = Feed(
            "\t                   1\tD:\\src\\",
            "\t  *多余文件   \t\t       5\textra-only.txt",
            "\t    新文件    \t\t    1500\tone.txt",
            "                  总数        复制        跳过       不匹配        失败        其他",
            "       目录:         1         0         1         0         0         0",
            "       文件:         1         1         0         0         0         1",
            "       字节:      1500      1500         0         0         0         5",
            "       时间:   0:00:00   0:00:00                       0:00:00   0:00:00",
            "   已结束: 2026年9月16日 19:02:24");

        var summary = parser.Build();

        Assert.NotNull(summary);
        Assert.Equal(1, summary.FilesTotal);
        Assert.Equal(1, summary.FilesCopied);
        Assert.Equal(0, summary.FilesSkipped);
        Assert.Equal(1, summary.Extras);
        Assert.Equal(1500, summary.BytesCopied);
    }

    [Fact]
    public void CountsOnlyTransferredFilesTowardsProgress()
    {
        var parser = Feed(
            "\t                   2\tD:\\src\\",
            "\t  *EXTRA File \t\t       5\textra.txt",
            "\t    New File  \t\t    2000\t中文文件.txt",
            "\t  New Dir          1\tD:\\src\\sub\\",
            "\t    New File  \t\t    3000\tb.txt");

        var progress = parser.Progress;

        // The destination-only extras row is listed but never copied, and the
        // directory rows are not files.
        Assert.Equal(2, progress.FilesDone);
        Assert.Equal(5000, progress.BytesDone);
    }

    [Fact]
    public void ExcludesLocalizedDestinationOnlyEntriesFromProgress()
    {
        var parser = Feed(
            "\t                   1\tD:\\src\\",
            "\t  *多余文件   \t\t       5\textra-only.txt",
            "\t    新文件    \t\t    1500\tone.txt");

        var progress = parser.Progress;

        Assert.Equal(1, progress.FilesDone);
        Assert.Equal(1500, progress.BytesDone);
    }

    [Fact]
    public void DirectoryRowsAreNotCountedAsFiles()
    {
        var parser = Feed(
            "\t                   4\tD:\\src\\",
            "\t                   0\tD:\\src\\empty\\",
            "\t                   1\tD:\\src\\sub\\",
            "\t  新目录           1\tD:\\src\\sub\\");

        Assert.Equal(0, parser.Progress.FilesDone);
        Assert.Equal(0, parser.Progress.BytesDone);
    }

    [Fact]
    public void TheFileFilterHeaderIsNotMistakenForTheSummary()
    {
        var parser = Feed("    Files : *.*", "\t    ", "  Options : *.* /BYTES /S /E /NP /XJ", "      文件: *.*");

        Assert.Null(parser.Build());
    }

    [Theory]
    [InlineData("2026/09/16 18:36:49 ERROR 32 (0x00000020) Copying File D:\\src\\sub\\b.txt")]
    [InlineData("2026/09/16 19:02:24 错误 32 (0x00000020) 正在复制文件 D:\\src\\locked.txt")]
    public void CollectsErrorLinesWithoutDependingOnTheMessageLanguage(string errorLine)
    {
        var parser = Feed(
            "\t    New File  \t\t    3000\tb.txt",
            errorLine,
            "The process cannot access the file because it is being used by another process.",
            "另一个程序正在使用此文件，进程无法访问。",
            "    Dirs :         1         1         0         0         0         0",
            "   Files :         3         2         0         0         1         0",
            "   Bytes :      6000      3000         0         0      3000         0");

        var summary = parser.Build();

        Assert.NotNull(summary);
        Assert.Equal(1, summary.FilesFailed);
        Assert.Equal(3000, summary.BytesFailed);
        var failure = Assert.Single(summary.Failures);
        Assert.Contains("(0x00000020)", failure);
        Assert.Contains(".txt", failure);
    }

    [Fact]
    public void IgnoresOrdinaryAndBannerLines()
    {
        var parser = Feed(
            "",
            "-------------------------------------------------------------------------------",
            "   ROBOCOPY     ::     Robust File Copy for Windows                              ",
            "   ROBOCOPY     ::     Windows 的可靠文件复制                              ",
            "  Options : *.* /BYTES /S /E /DCOPY:DA /COPY:DAT /NP /XJ /R:1000000 /W:30 ",
            "      选项: *.* /BYTES /S /E /DCOPY:DA /COPY:DAT /NP /XJ /R:2 /W:2 ",
            "   Speed :           3,000,000 Bytes/sec.",
            "   已结束: 2026年9月16日 19:02:24",
            "  开始时间: 2026年9月16日 19:01:53");

        Assert.Null(parser.Build());
        Assert.Equal(0, parser.Progress.FilesDone);
        Assert.Equal(0, parser.Progress.BytesDone);
    }

    [Fact]
    public void ReportsNoSummaryWhenNothingWasPrinted()
    {
        Assert.Null(new RobocopyOutputParser().Build());
    }

    [Theory]
    [InlineData("\t    New File  \t\t    1000\ta.txt", true)]
    [InlineData("\t    新文件    \t\t    1500\tone.txt", true)]
    [InlineData("\t  *EXTRA File \t\t       5\textra.txt", true)]
    [InlineData("\t  *多余文件   \t\t       5\textra-only.txt", true)]
    [InlineData("\t    New File  \t\t    2000\tname with spaces.txt", true)]
    [InlineData("\t                   2\tD:\\src\\", false)]
    [InlineData("\t  New Dir          0\tD:\\src\\empty\\", false)]
    [InlineData("\t  新目录           1\tD:\\src\\sub\\", false)]
    [InlineData("   Files :         3         2         1         0         0         1", false)]
    [InlineData("", false)]
    public void IsFileRowMatchesPerFileRowsOnly(string line, bool expected) =>
        Assert.Equal(expected, RobocopyOutputParser.IsFileRow(line));

    private static RobocopyOutputParser Feed(params string[] lines)
    {
        var parser = new RobocopyOutputParser();
        foreach (var line in lines) parser.Add(line);
        return parser;
    }
}

public sealed class ByteSizeTests
{
    [Theory]
    [InlineData(0, "0 B")]
    [InlineData(999, "999 B")]
    [InlineData(1024, "1 KB")]
    [InlineData(2500, "2.4 KB")]
    [InlineData(5000, "4.9 KB")]
    [InlineData(1048576, "1 MB")]
    [InlineData(3221225472, "3 GB")]
    public void FormatsByteCounts(long bytes, string expected) =>
        Assert.Equal(expected, ByteSize.Format(bytes));
}
