using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;

namespace Infrastructure.Services;

// Internal orchestration only. A durable success row is the publication gate;
// staging a complete file does not publish it. No default authorization adapter.
public sealed class IndependentExportArtifactCoordinator(IndependentExportJobRepository jobs,
    IndependentExportArtifactStorage storage,IIndependentExportAccess access,TimeProvider clock)
{
    private static ServiceExeption Denied()=>new("فایل خروجی گزارش معتبر نیست یا در دسترس نیست.");

    private async Task<IndependentExportJob> CurrentRunning(IndependentExportOwner owner,Guid id,long revision,
        Guid lease,CancellationToken ct)
    {
        var job=await jobs.Find(owner,id,ct);
        var now=clock.GetUtcNow();
        if(job==null||job.Revision!=revision||job.Status!=IndependentExportJobStatus.Running||
            lease==Guid.Empty||job.Lease!=lease||job.LeaseUntil==null||
            now<job.Updated||now>=job.LeaseUntil.Value)throw Denied();
        return job;
    }

    private async Task<IndependentExportJob> CurrentSucceeded(IndependentExportOwner owner,Guid id,CancellationToken ct)
    {
        var job=await jobs.Find(owner,id,ct);
        if(job==null||job.Status!=IndependentExportJobStatus.Succeeded||job.Artifact==null)throw Denied();
        return job;
    }

    // Finalize a renderer-owned stream within the supplied current lease/revision.
    // Renewal during this operation invalidates the snapshot; the future worker
    // must coordinate heartbeat and finalization rather than retry stale writes.
    public async Task<IndependentExportJob> CompleteFromStream(IndependentExportOwner owner,Guid id,long revision,
        Guid lease,Stream source,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var job=await CurrentRunning(owner,id,revision,lease,ct);
        await access.RequireCurrent(job.Request,IndependentExportAccessOperation.Publish,ct);
        job=await CurrentRunning(owner,id,revision,lease,ct);
        var artifact=await storage.Stage(job,lease,source,ct);
        // A cancellation, recovery, renewal or revocation during staging must
        // not expose a candidate. Never delete candidate bytes on a lost CAS.
        job=await CurrentRunning(owner,id,revision,lease,ct);
        await access.RequireCurrent(job.Request,IndependentExportAccessOperation.Publish,ct);
        ct.ThrowIfCancellationRequested();
        var completed=await jobs.Complete(id,revision,lease,artifact,ct);
        if(completed==null)throw Denied();
        return completed;
    }

    // Internal candidate is bound to the exact claim, not a caller-supplied
    // hash or path. It remains private until the latest revision CAS succeeds.
    internal sealed record StagedCandidate(Guid Id,IndependentExportJobRequest Request,
        Guid Lease,long MinimumRevision,IndependentExportArtifact Artifact);

    // Heartbeat owns the metadata context throughout this operation. The
    // supplied callback reads only its latest successfully renewed snapshot.
    internal async Task<StagedCandidate> PrepareWhileRenewing(IndependentExportJob claimed,
        Func<IndependentExportJob> current,Stream source,CancellationToken ct)
    {
        IndependentExportJob Require()
        {
            ct.ThrowIfCancellationRequested();
            var job=current();
            var now=clock.GetUtcNow();
            if(job.Id!=claimed.Id||!job.Request.MatchesRetry(claimed.Request)||
                job.Status!=IndependentExportJobStatus.Running||job.Lease!=claimed.Lease||
                job.Lease==null||job.Lease==Guid.Empty||job.Revision<claimed.Revision||
                job.LeaseUntil==null||now<job.Updated||now>=job.LeaseUntil.Value)throw Denied();
            return job;
        }
        var initial=Require();
        await access.RequireCurrent(initial.Request,IndependentExportAccessOperation.Publish,ct);
        initial=Require();
        var artifact=await storage.StageRenewable(initial,source,current,ct);
        var staged=Require();
        await access.RequireCurrent(staged.Request,IndependentExportAccessOperation.Publish,ct);
        var latest=Require();
        return new(latest.Id,latest.Request,latest.Lease!.Value,latest.Revision,artifact);
    }

    // Only after stopping and joining the heartbeat may the worker use the
    // shared metadata context. Never retry a failed CAS against a newer lease.
    internal async Task<IndependentExportJob> CommitStaged(IndependentExportJob latest,StagedCandidate candidate,
        CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(latest.Id!=candidate.Id||latest.Lease!=candidate.Lease||latest.Revision<candidate.MinimumRevision||
            !latest.Request.MatchesRetry(candidate.Request))throw Denied();
        var job=await CurrentRunning(latest.Request.Owner,latest.Id,latest.Revision,candidate.Lease,ct);
        if(!job.Request.MatchesRetry(candidate.Request))throw Denied();
        var completed=await jobs.Complete(job.Id,job.Revision,candidate.Lease,candidate.Artifact,ct);
        return completed??throw Denied();
    }

    // Return only a verified stream from current authorized, durable success.
    // Recheck after the potentially long verification pass; dispose on failure.
    // The caller must own/dispose the returned stream.
    public async Task<Stream> OpenCompleted(IndependentExportOwner owner,Guid id,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var job=await CurrentSucceeded(owner,id,ct);
        await access.RequireCurrent(job.Request,IndependentExportAccessOperation.Download,ct);
        var current=await CurrentSucceeded(owner,id,ct);
        if(current.Revision!=job.Revision||current.Artifact!=job.Artifact)throw Denied();
        var stream=await storage.Open(current,owner,ct);
        try
        {
            await access.RequireCurrent(current.Request,IndependentExportAccessOperation.Download,ct);
            var final=await CurrentSucceeded(owner,id,ct);
            if(final.Revision!=current.Revision||final.Artifact!=current.Artifact)throw Denied();
            ct.ThrowIfCancellationRequested();
            return stream;
        }
        catch{await stream.DisposeAsync();throw;}
    }
}
