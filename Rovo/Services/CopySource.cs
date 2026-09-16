using System.IO;

namespace Rovo.Services;

// Robocopy copies folder to folder: its source and destination are always directories,
// and its optional third argument restricts which files are copied. A source that names
// a single file is therefore expressed as the folder holding it plus a filter for that
// name, which keeps the file's name and leaves every other Rovo feature - preview,
// progress, summary, failures - working unchanged.
public static class CopySource
{
    public static (string Directory, string? Filter) Resolve(string source)
    {
        if (!File.Exists(source)) return (source, null);
        var directory = Path.GetDirectoryName(Path.TrimEndingDirectorySeparator(source));
        return string.IsNullOrEmpty(directory) ? (source, null) : (directory, Path.GetFileName(source));
    }
}
