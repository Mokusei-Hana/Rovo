using Rovo.Models;

namespace Rovo.Services;

public interface IRobocopyService
{
    // progress receives a snapshot after every output line that changed a counter.
    // Implementations must not marshal to a synchronization context; callers poll
    // the latest value instead of handling an event per file.
    Task<CopyResult> RunAsync(
        CopyRequest request,
        IProgress<string> output,
        IProgress<CopyProgress> progress,
        CancellationToken cancellationToken);
}
