using Rovo.Models;

namespace Rovo.Services;

public static class RobocopyArguments
{
    public static IReadOnlyList<string> Build(CopyRequest request)
    {
        var (directory, filter) = CopySource.Resolve(request.Source);
        var arguments = new List<string> { directory, request.Destination };
        if (filter is not null)
        {
            // Restricts the copy to that one name.
            arguments.Add(filter);
        }
        else
        {
            switch (request.Subfolders)
            {
                case SubfolderMode.None: break;
                case SubfolderMode.NonEmpty: arguments.Add("/S"); break;
                case SubfolderMode.All: arguments.Add("/E"); break;
                default: throw new ArgumentOutOfRangeException(nameof(request));
            }
        }
        arguments.Add($"/R:{request.Retries}");
        arguments.Add($"/W:{request.RetryDelaySeconds}");
        arguments.Add("/XJ");
        arguments.Add("/NP");
        if (request.Move)
        {
            // /MOVE also removes the source directories, which is what moving a folder
            // means. For a single file /MOV is used instead: /MOVE would be free to
            // remove the folder holding it once that folder empties.
            arguments.Add(filter is not null ? "/MOV" : "/MOVE");
        }
        // Exact byte counts: the summary sizes are otherwise locale-formatted
        // abbreviations such as "5.8 k", which cannot be parsed reliably.
        arguments.Add("/BYTES");
        // List only: reports what a real run would do without changing anything.
        if (request.ListOnly) arguments.Add("/L");
        return arguments;
    }
}
