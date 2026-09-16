namespace Rovo.Models;

public enum CopyOutcome { Completed, Attention, Failed, Canceled }

public sealed record CopyResult(int? ExitCode, CopyOutcome Outcome, CopySummary? Summary = null)
{
    public static CopyResult FromExitCode(int code, CopySummary? summary = null) =>
        new(code, code switch
        {
            0 or 1 => CopyOutcome.Completed,
            >= 2 and <= 7 => CopyOutcome.Attention,
            _ => CopyOutcome.Failed
        }, summary);
}
