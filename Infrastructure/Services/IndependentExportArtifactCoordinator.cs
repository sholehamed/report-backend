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
