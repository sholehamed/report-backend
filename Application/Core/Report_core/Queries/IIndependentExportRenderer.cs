namespace Application.Core.Report_core.Queries;

// Internal renderer contract. Implementations must rebind the frozen logical
// inputs against the pinned definition and current permissions, honor cancellation,
// use their own data context, and return a completed readable stream positioned
// at the beginning. Do not return a lazy query that still executes during staging.
// The worker owns and disposes the stream. No default buffered renderer.
public interface IIndependentExportRenderer
{
    Task<Stream> Render(IndependentExportJobRequest request,CancellationToken ct=default);
}
