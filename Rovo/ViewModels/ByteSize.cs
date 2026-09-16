using System.Globalization;

namespace Rovo.ViewModels;

// Renders byte counts for the progress and summary lines. 1024-based, matching the
// abbreviations Robocopy prints itself.
public static class ByteSize
{
    private static readonly string[] Units = ["KB", "MB", "GB", "TB", "PB"];

    public static string Format(long bytes)
    {
        if (bytes < 1024) return string.Format(CultureInfo.InvariantCulture, "{0} B", bytes);
        double value = bytes;
        var unit = -1;
        while (value >= 1024 && unit < Units.Length - 1)
        {
            value /= 1024;
            unit++;
        }
        return string.Format(CultureInfo.InvariantCulture, "{0:0.#} {1}", value, Units[unit]);
    }
}
