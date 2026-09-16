using System.Globalization;
using Rovo.Models;

namespace Rovo.Services;

// Parses Robocopy's streamed console output.
//
// Robocopy's output is localized: on a zh-CN system the summary rows read
// "目录:", "文件:", "字节:" and a failure reads "错误 32 (0x00000020)". Matching its
// words would therefore only work in one language, so nothing here is matched by
// text:
//
//  * Summary rows are found by shape. The table always prints directories, files,
//    bytes, then times, and only the first three rows hold six plain integers, so
//    they are identified by position.
//  * A failure is found by the "(0x…)" code, which is not translated, preceded by a
//    plain integer.
//  * A per-file row is found by layout: it starts with a tab and carries at least
//    five tab-separated fields, the second to last being the size in bytes.
//    Directory rows carry only three fields, which keeps them out of the totals.
//  * Destination-only entries are marked with a leading "*" in every locale, and are
//    listed but never copied, so they are excluded from the transferred counts.
public sealed class RobocopyOutputParser
{
    // Total, Copied, Skipped, Mismatch, FAILED, Extras
    private const int Columns = 6;
    private const int MaxFailures = 200;

    private readonly object gate = new();
    private readonly long[] files = new long[Columns];
    private readonly long[] bytes = new long[Columns];
    private readonly List<string> failures = [];
    private int summaryRows;
    private bool sawFiles;
    private bool sawBytes;
    private bool failuresTruncated;
    private long bytesDone;
    private int filesDone;

    public CopyProgress Progress
    {
        get { lock (gate) return new CopyProgress(bytesDone, filesDone); }
    }

    // Both stream drains call this concurrently, and they must not interleave.
    public CopyProgress Add(string line)
    {
        lock (gate)
        {
            if (TryReadSummaryRow(line, out var row))
            {
                switch (summaryRows++)
                {
                    case 1: row.CopyTo(files, 0); sawFiles = true; break;
                    case 2: row.CopyTo(bytes, 0); sawBytes = true; break;
                }
            }
            else if (TryReadFailure(line, out var failure)) AddFailure(failure);
            else if (TryReadTransferredSize(line, out var size))
            {
                bytesDone += size;
                filesDone++;
            }
            return new CopyProgress(bytesDone, filesDone);
        }
    }

    public CopySummary? Build()
    {
        lock (gate)
        {
            if (!sawFiles && !sawBytes) return null;
            return new CopySummary(
                FilesTotal: (int)files[0],
                FilesCopied: (int)files[1],
                FilesSkipped: (int)files[2],
                FilesFailed: (int)files[4],
                Extras: (int)files[5],
                BytesTotal: bytes[0],
                BytesCopied: bytes[1],
                BytesSkipped: bytes[2],
                BytesFailed: bytes[4],
                Failures: failures.ToArray(),
                FailuresTruncated: failuresTruncated);
        }
    }

    // Any per-file row, transferred or destination-only. Used to keep the compact log
    // view readable without suppressing the rows live progress is counted from.
    public static bool IsFileRow(string line) =>
        line.Length > 0 && line[0] == '\t' && line.Split('\t').Length >= 5;

    private void AddFailure(string failure)
    {
        if (failures.Count >= MaxFailures) { failuresTruncated = true; return; }
        failures.Add(failure);
    }

    // Summary rows are indented with spaces; output rows are indented with a tab.
    private static bool TryReadSummaryRow(string line, out long[] values)
    {
        values = [];
        if (line.Length == 0 || line[0] == '\t') return false;
        var colon = line.IndexOf(':');
        if (colon < 0) return false;

        var tokens = line[(colon + 1)..].Split(' ', StringSplitOptions.RemoveEmptyEntries);
        // Exactly six plain integers. The header block's own filter line ("文件: *.*")
        // and the times row (which holds clock values) both fail this.
        if (tokens.Length != Columns) return false;

        var parsed = new long[Columns];
        for (var i = 0; i < Columns; i++)
        {
            if (!long.TryParse(tokens[i], NumberStyles.Integer, CultureInfo.InvariantCulture, out parsed[i]))
                return false;
        }
        values = parsed;
        return true;
    }

    private static bool TryReadTransferredSize(string line, out long size)
    {
        size = 0;
        if (line.Length == 0 || line[0] != '\t') return false;
        var fields = line.Split('\t');
        if (fields.Length < 5) return false;
        if (fields[1].TrimStart().StartsWith('*')) return false;
        return long.TryParse(fields[^2].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out size)
            && fields[^1].Length > 0;
    }

    private static bool TryReadFailure(string line, out string failure)
    {
        failure = "";
        // The "(0x…)" detail code is the one part of an error report Robocopy does
        // not translate; the words around it are.
        var marker = line.IndexOf("(0x", StringComparison.OrdinalIgnoreCase);
        if (marker <= 0) return false;
        // Take the last whole word before the parenthesis and require a plain integer.
        var head = line[..marker].TrimEnd();
        var codeStart = head.LastIndexOf(' ');
        var code = codeStart < 0 ? head : head[(codeStart + 1)..];
        if (!int.TryParse(code, NumberStyles.Integer, CultureInfo.InvariantCulture, out _)) return false;
        failure = line.Trim();
        return true;
    }
}
