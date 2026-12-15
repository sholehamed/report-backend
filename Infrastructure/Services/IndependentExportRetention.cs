using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

public sealed record IndependentExportCleanupResult(int Removed,int Deferred,bool HasMore);

// Internal maintenance operations, not a user-facing permission boundary.
// Keep the expiry tombstone even after successful filesystem cleanup.
public sealed class IndependentExportRetention(IndependentExportJobRepository jobs,
    IndependentExportArtifactStorage storage,IConfiguration configuration,TimeProvider clock)
{
    internal (TimeSpan Retention,TimeSpan Grace,int BatchSize) Policy()
    {
        var hours=configuration.GetValue("ReportExport:Jobs:RetentionHours",24);
        var grace=configuration.GetValue("ReportExport:Jobs:CleanupGraceSeconds",300);
        var batch=configuration.GetValue("ReportExport:Jobs:CleanupBatchSize",128);
        if(hours is <1 or >8760||grace is <30 or >86400||batch is <1 or >1024)
            throw new ServiceExeption("تنظیمات نگهداری خروجی گزارش معتبر نیست.");
        return (TimeSpan.FromHours(hours),TimeSpan.FromSeconds(grace),batch);
    }

    public Task<IndependentExportJob?> Expire(IndependentExportOwner owner,Guid id,long revision,
        CancellationToken ct=default)
        =>jobs.Expire(owner,id,revision,Policy().Retention,ct);

    // Re-read durable metadata every time. Never use a pre-expiry snapshot or
    // remove candidates based on file timestamps alone.
    public async Task<IndependentExportCleanupResult?> CleanExpired(IndependentExportOwner owner,Guid id,
        CancellationToken ct=default)
    {
        var policy=Policy();
        var job=await jobs.Find(owner,id,ct);
        if(job==null||job.Status!=IndependentExportJobStatus.Expired||
            clock.GetUtcNow()-job.Updated<policy.Grace)return null;
        return storage.CleanupExpired(job,policy.BatchSize,ct);
    }
}
