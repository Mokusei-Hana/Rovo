namespace Rovo.Models;

// The parsed Robocopy summary table. Robocopy's own labels are English on every
// locale, so the rows are matched by their literal text rather than by position.
// A list-only run reports what a real run would copy in the same Copied column.
public sealed record CopySummary(
    int FilesTotal,
    int FilesCopied,
    int FilesSkipped,
    int FilesFailed,
    int Extras,
    long BytesTotal,
    long BytesCopied,
    long BytesSkipped,
    long BytesFailed,
    IReadOnlyList<string> Failures,
    bool FailuresTruncated = false)
{
    public static CopySummary Empty { get; } =
        new(0, 0, 0, 0, 0, 0, 0, 0, 0, []);

    // A run has work to do when Robocopy would copy at least one file.
    public bool HasWork => FilesCopied > 0 || BytesCopied > 0;
}
