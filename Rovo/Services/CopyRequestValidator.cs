using System.IO;
using Rovo.Models;

namespace Rovo.Services;

public static class CopyRequestValidator
{
    public static string? Validate(CopyRequest request)
    {
        if (!Enum.IsDefined(request.Subfolders))
            return "请选择子文件夹的复制方式。";
        if (request.Retries < 0 || request.RetryDelaySeconds < 0)
            return "重试次数和间隔必须是大于或等于 0 的整数。";

        try
        {
            if (!IsOrdinaryAbsolutePath(request.Source) || !IsOrdinaryAbsolutePath(request.Destination))
                return "请输入源文件夹和目标文件夹的绝对路径（本地或 UNC 网络路径）。";

            var source = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Source));
            var destination = Path.TrimEndingDirectorySeparator(Path.GetFullPath(request.Destination));
            if (string.Equals(source, destination, StringComparison.OrdinalIgnoreCase) ||
                IsWithin(source, destination) || IsWithin(destination, source))
                return "为确保安全，源文件夹与目标文件夹不能相同，也不能互相包含。";

            if (!Directory.Exists(source))
                return "源文件夹不存在或无法访问。";
            if (File.Exists(destination))
                return "目标路径是文件，请选择文件夹路径。";
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or IOException or UnauthorizedAccessException)
        {
            return "文件夹路径无效或无法访问。";
        }

        return null;
    }

    private static bool IsOrdinaryAbsolutePath(string path) =>
        !string.IsNullOrWhiteSpace(path) && Path.IsPathFullyQualified(path) &&
        path.IndexOfAny(Path.GetInvalidPathChars()) < 0 &&
        path.IndexOfAny(['*', '?', '"']) < 0 &&
        !path.StartsWith(@"\\.\", StringComparison.Ordinal) &&
        !path.StartsWith(@"\\?\", StringComparison.Ordinal);

    private static bool IsWithin(string candidate, string parent)
    {
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return candidate.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    }
}
