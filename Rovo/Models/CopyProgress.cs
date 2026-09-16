namespace Rovo.Models;

// Live counters taken from Robocopy's own per-file rows. Only files Robocopy acts
// on are listed, so these count real work rather than a directory scan.
public readonly record struct CopyProgress(long BytesDone, int FilesDone)
{
    public static CopyProgress None => default;
}
