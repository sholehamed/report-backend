using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Must derive the owner from the authenticated server-side caller, never from
// route/body IDs, unvalidated headers or a queued job. No default implementation.
public interface IIndependentExportAuthenticatedCaller
{
    Task<IndependentExportOwner?> Resolve(CancellationToken ct=default);
}

// Safe projection: no frozen inputs, identity, definition hash, lease, artifact
// hash or filesystem path crosses this boundary.
public sealed record IndependentExportJobView(Guid Id,string Status,long Revision,
    string Format,DateTimeOffset Created,DateTimeOffset Updated,bool CanDownload);

public sealed record IndependentExportJobHistory(int Page,bool HasMore,IReadOnlyList<IndependentExportJobView> Items);

// Internal request-scoped facade; no HTTP routes or production DI registration.
// Use a dedicated metadata context and fresh verified data scope per operation.
public sealed class IndependentExportJobManagement(IndependentExportJobRepository jobs,
    IndependentExportArtifactStorage storage,IIndependentExportJobScopeFactory scopes,
    IIndependentExportAuthenticatedCaller caller,IConfiguration configuration,TimeProvider clock)
{
    private static ServiceExeption Denied()=>new("درخواست خروجی گزارش معتبر نیست یا در دسترس نیست.");

    private void RequireEnabled(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!configuration.GetValue<bool>("ReportExport:Jobs:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Management:Enabled"))throw Denied();
    }

    private async Task<IndependentExportOwner> Current(CancellationToken ct)
    {
        RequireEnabled(ct);
        var owner=await caller.Resolve(ct);
        RequireEnabled(ct);
        if(owner==null||owner.User==Guid.Empty||owner.Role==Guid.Empty||owner.Organization==Guid.Empty)
            throw Denied();
        return owner;
    }

    private async Task RequireCaller(IndependentExportOwner owner,CancellationToken ct)
    {
        if(await Current(ct)!=owner)throw Denied();
    }

    private async Task<IndependentExportJob> Find(IndependentExportOwner owner,Guid id,CancellationToken ct)
    {
        if(id==Guid.Empty)throw Denied();
        return await jobs.Find(owner,id,ct)??throw Denied();
    }

    private static IndependentExportJobView View(IndependentExportJob job)
        =>new(job.Id,job.Status.ToString(),job.Revision,job.Request.Format,job.Created,job.Updated,
            job.Status==IndependentExportJobStatus.Succeeded&&job.Artifact!=null);

    public async Task<IndependentExportJobView> Status(Guid id,CancellationToken ct=default)
        =>await AuthorizedStatus(await Current(ct),id,ct);

    private async Task<IndependentExportJobView> AuthorizedStatus(IndependentExportOwner owner,Guid id,CancellationToken ct)
    {
        var job=await Find(owner,id,ct);
        await using var scope=await scopes.Open(job.Request,ct)??throw Denied();
        await scope.Access.RequireCurrent(job.Request,IndependentExportAccessOperation.Execute,ct);
        await RequireCaller(owner,ct);
        var latest=await Find(owner,id,ct);
        if(!latest.Request.MatchesRetry(job.Request))throw Denied();
        RequireEnabled(ct);
        return View(latest);
    }

    public async Task<IndependentExportJobHistory> History(Guid report,int page,CancellationToken ct=default)
    {
        var owner=await Current(ct);
        var candidates=await jobs.HistoryCandidates(owner,report,page,ct);
        var items=new List<IndependentExportJobView>();
        foreach(var id in candidates.Take(IndependentExportJobRepository.HistoryPageSize))
        {
            ct.ThrowIfCancellationRequested();
            await RequireCaller(owner,ct);
            try
            {
                // Apply the same current report/revision/field/organization
                // authorization as a direct status request. Never return denied IDs.
                items.Add(await AuthorizedStatus(owner,id,ct));
            }
            catch(ServiceExeption)
            {
                // A stale or inaccessible definition is not history metadata
                // the caller may see. Do not mask caller changes or cancellation.
            }
            await RequireCaller(owner,ct);
        }
        await RequireCaller(owner,ct);
        return new(page,page<IndependentExportJobRepository.HistoryMaxPage&&
            candidates.Count>IndependentExportJobRepository.HistoryPageSize,items.AsReadOnly());
    }

    // Exact revision only: no automatic mutation of a newer worker lease.
    public async Task<IndependentExportJobView> Cancel(Guid id,long revision,CancellationToken ct=default)
    {
        var owner=await Current(ct);
        var job=await Find(owner,id,ct);
        if(revision<1||job.Revision!=revision)throw Denied();
        await using var scope=await scopes.Open(job.Request,ct)??throw Denied();
        await scope.Access.RequireCurrent(job.Request,IndependentExportAccessOperation.Execute,ct);
        await RequireCaller(owner,ct);
        var cancelled=await jobs.Cancel(owner,id,revision,ct)??throw Denied();
        return View(cancelled);
    }

    // The returned stream belongs to the caller. Even scope disposal failure or
    // an authenticated caller change after verification must close the stream.
    public async Task<Stream> Download(Guid id,CancellationToken ct=default)
    {
        var owner=await Current(ct);
        var job=await Find(owner,id,ct);
        if(job.Status!=IndependentExportJobStatus.Succeeded||job.Artifact==null)throw Denied();
        Stream? stream=null;
        try
        {
            await using(var scope=await scopes.Open(job.Request,ct)??throw Denied())
            {
                var coordinator=new IndependentExportArtifactCoordinator(jobs,storage,scope.Access,clock);
                stream=await coordinator.OpenCompleted(owner,id,ct);
                await RequireCaller(owner,ct);
                var latest=await Find(owner,id,ct);
                if(latest.Status!=IndependentExportJobStatus.Succeeded||latest.Revision!=job.Revision||
                    latest.Artifact!=job.Artifact||!latest.Request.MatchesRetry(job.Request))throw Denied();
            }
            RequireEnabled(ct);
            return stream;
        }
        catch
        {
            if(stream!=null)await stream.DisposeAsync();
            throw;
        }
    }
}
