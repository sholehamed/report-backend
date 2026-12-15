using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public enum IndependentExportWorkerResult { Idle, Succeeded, Failed, LeaseLost, HeartbeatUnavailable }

// One invocation processes at most one claim. No scheduler or production
// registration. The metadata context is dedicated to this worker; every
// claim opens its own authorized data scope after the heartbeat starts.
// Never invoke RunOne concurrently on the same instance.
public sealed class IndependentExportWorker(IndependentExportJobRepository jobs,
    IndependentExportArtifactStorage storage,IIndependentExportJobScopeFactory scopes,
    IConfiguration configuration,TimeProvider clock)
{
    private (TimeSpan Lease,TimeSpan Heartbeat,int MaxAttempts) Policy()
    {
        var lease=configuration.GetValue("ReportExport:Jobs:LeaseSeconds",120);
        var heartbeat=configuration.GetValue("ReportExport:Jobs:HeartbeatSeconds",30);
        var attempts=configuration.GetValue("ReportExport:Jobs:MaxAttempts",3);
        if(lease is <5 or >1800||heartbeat is <1 or >300||heartbeat>lease/3||attempts is <1 or >10)
            throw new ServiceExeption("تنظیمات اجرای خروجی گزارش معتبر نیست.");
        return (TimeSpan.FromSeconds(lease),TimeSpan.FromSeconds(heartbeat),attempts);
    }

    private sealed record Pulse(IndependentExportJob Job,IndependentExportWorkerResult? Error);

    private sealed class LeaseSnapshot(IndependentExportJob initial)
    {
        private IndependentExportJob latest=initial;
        public IndependentExportJob Read()=>Volatile.Read(ref latest);
        public void Update(IndependentExportJob job)=>Volatile.Write(ref latest,job);
    }

    // Heartbeat is the sole metadata-context user during rendering and staging. Stop cancels
    // the delay, not an already-issued renewal: join it before finalization.
    private async Task<Pulse> Beat(IndependentExportJob job,LeaseSnapshot snapshot,TimeSpan lease,TimeSpan interval,
        CancellationTokenSource work,CancellationToken stop,CancellationToken host)
    {
        try
        {
            while(true)
            {
                try{await Task.Delay(interval,clock,stop);}
                catch(OperationCanceledException) when(stop.IsCancellationRequested){return new(job,null);}
                if(stop.IsCancellationRequested)return new(job,null);
                host.ThrowIfCancellationRequested();
                var renewed=await jobs.Renew(job.Id,job.Revision,job.Lease!.Value,lease,host);
                if(renewed==null){work.Cancel();return new(job,IndependentExportWorkerResult.LeaseLost);}
                job=renewed;
                snapshot.Update(renewed);
            }
        }
        catch(ServiceExeption)
        {
            work.Cancel();
            return new(job,IndependentExportWorkerResult.LeaseLost);
        }
        catch(OperationCanceledException) when(host.IsCancellationRequested)
        {
            work.Cancel();
            return new(job,IndependentExportWorkerResult.HeartbeatUnavailable);
        }
        catch(Exception)
        {
            // Unknown renewal outcome: never proceed or mark failed with stale
            // metadata. Recover by lease expiry. No raw exception in the result.
            work.Cancel();
            return new(job,IndependentExportWorkerResult.HeartbeatUnavailable);
        }
    }

    private async Task<IndependentExportWorkerResult> FailCurrent(IndependentExportJob job,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        try
        {
            var failed=await jobs.Fail(job.Id,job.Revision,job.Lease!.Value,ct);
            return failed!=null?IndependentExportWorkerResult.Failed:IndependentExportWorkerResult.LeaseLost;
        }
        catch(ServiceExeption){return IndependentExportWorkerResult.LeaseLost;}
    }

    public async Task<IndependentExportWorkerResult> RunOne(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var policy=Policy();
        var claimed=await jobs.Claim(policy.Lease,policy.MaxAttempts,ct);
        if(claimed==null)return IndependentExportWorkerResult.Idle;
        // The authorization adapter must not use the metadata context shared
        // with heartbeat; its own dependencies may perform independent reads.
        using var work=CancellationTokenSource.CreateLinkedTokenSource(ct);
        using var stop=CancellationTokenSource.CreateLinkedTokenSource(ct);
        var snapshot=new LeaseSnapshot(claimed);
        var pulse=Beat(claimed,snapshot,policy.Lease,policy.Heartbeat,work,stop.Token,ct);
        IIndependentExportJobScope? scope=null;
        IndependentExportArtifactCoordinator? artifacts=null;
        Stream? source=null;
        IndependentExportArtifactCoordinator.StagedCandidate? candidate=null;
        bool renderFailed=false;
        try
        {
            try
            {
                scope=await scopes.Open(claimed.Request,work.Token);
                if(scope==null)throw IndependentExportRowSpoolStorage.Denied();
                var access=scope.Access;
                var renderer=scope.Renderer;
                artifacts=new IndependentExportArtifactCoordinator(jobs,storage,access,clock);
                await access.RequireCurrent(claimed.Request,IndependentExportAccessOperation.Execute,work.Token);
                work.Token.ThrowIfCancellationRequested();
                source=await renderer.Render(claimed.Request,work.Token);
                if(source==null||!source.CanRead)renderFailed=true;
                else candidate=await artifacts.PrepareWhileRenewing(claimed,snapshot.Read,source,work.Token);
            }
            catch(Exception)
            {
                // A renderer, staging or access failure is recorded only if we still
                // own the claim. Host shutdown and heartbeat loss take priority.
                renderFailed=true;
            }
            finally{stop.Cancel();}
            var outcome=await pulse;
            ct.ThrowIfCancellationRequested();
            if(outcome.Error is IndependentExportWorkerResult error)return error;
            var current=outcome.Job;
            if(renderFailed||candidate==null||artifacts==null)return await FailCurrent(current,ct);
            // Join heartbeat first; grant a fresh full lease window if time
            // advanced. Coordinator commits the already staged candidate with this exact revision.
            if(clock.GetUtcNow()>current.Updated)
            {
                try
                {
                    var renewed=await jobs.Renew(current.Id,current.Revision,current.Lease!.Value,policy.Lease,ct);
                    if(renewed==null)return IndependentExportWorkerResult.LeaseLost;
                    current=renewed;
                }
                catch(ServiceExeption){return IndependentExportWorkerResult.LeaseLost;}
            }
            try
            {
                await artifacts.CommitStaged(current,candidate,ct);
                return IndependentExportWorkerResult.Succeeded;
            }
            catch(ServiceExeption){return await FailCurrent(current,ct);}
            catch(IOException){return await FailCurrent(current,ct);}
            catch(UnauthorizedAccessException){return await FailCurrent(current,ct);}
            // An unknown database/commit error is not converted into failure.
            // Let the caller handle it; durable state/lease recovery decides.
        }
        finally
        {
            try{if(source!=null)await source.DisposeAsync();}
            finally{if(scope!=null)await scope.DisposeAsync();}
        }
    }
}
