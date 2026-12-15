using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public sealed record IndependentExportMaintenanceCursor(long UpdatedUtcTicks,Guid Id);
public sealed record IndependentExportMaintenanceItem(Guid Id,IndependentExportOwner Owner,long Revision,
    bool Expired,long UpdatedUtcTicks);
public sealed record IndependentExportMaintenancePage(IndependentExportMaintenanceCursor? Next,
    int Recovered,int Scanned,int Expired,int CleanedFiles,int DeferredFiles,int IncompleteJobs,int Errors);

// One bounded maintenance pass, deliberately not a hosted service. A scheduler
// may continue with Next and start a fresh cycle when Next is null. A restart
// can safely begin again; no cleanup depends on in-memory completion markers.
public sealed class IndependentExportMaintenance(IndependentExportJobRepository jobs,
    IndependentExportRetention retention,IConfiguration configuration,TimeProvider clock)
{
    public async Task<IndependentExportMaintenancePage> RunPage(IndependentExportMaintenanceCursor? after,
        int maxAttempts,CancellationToken ct=default)
    {
        var policy=retention.Policy();
        var batch=configuration.GetValue("ReportExport:Jobs:MaintenanceBatchSize",32);
        var recovery=configuration.GetValue("ReportExport:Jobs:RecoveryBatchSize",8);
        if(batch is <1 or >256||recovery is <1 or >64||maxAttempts is <1 or >10)
            throw new ServiceExeption("تنظیمات نگهداری صف خروجی گزارش معتبر نیست.");
        int recovered=0,expired=0,removed=0,deferred=0,incomplete=0,errors=0;
        for(var i=0;i<recovery;i++)
        {
            ct.ThrowIfCancellationRequested();
            if(await jobs.RecoverOne(maxAttempts,ct)==null)break;
            recovered++;
        }
        var now=clock.GetUtcNow();
        var rows=await jobs.DiscoverMaintenance(now-policy.Retention,now-policy.Grace,after,batch,ct);
        foreach(var item in rows)
        {
            ct.ThrowIfCancellationRequested();
            // The observed revision is only a discovery snapshot. All writes
            // and deletions still require fresh durable, scoped state.
            if(!item.Expired)
            {
                if(await retention.Expire(item.Owner,item.Id,item.Revision,ct)!=null)expired++;
                continue;
            }
            try
            {
                var result=await retention.CleanExpired(item.Owner,item.Id,ct);
                if(result==null)continue;
                removed+=result.Removed;deferred+=result.Deferred;
                if(result.HasMore||result.Deferred>0)incomplete++;
            }
            catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or ServiceExeption)
            {
                // A failed private folder must not starve other records. Return
                // counts only; a later cycle retries. Database failures propagate.
                errors++;
            }
        }
        var next=rows.Count==batch?new IndependentExportMaintenanceCursor(rows[^1].UpdatedUtcTicks,rows[^1].Id):null;
        return new(next,recovered,rows.Count,expired,removed,deferred,incomplete,errors);
    }
}
