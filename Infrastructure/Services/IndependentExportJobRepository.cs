using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Infrastructure.Services;

// Internal metadata repository. Use a fresh, dedicated context per operation scope.
// Callers must establish current authorization independently. Not an HTTP service.
public sealed class IndependentExportJobRepository(ApplicationDbContext db,TimeProvider clock,IndependentExportQueuePolicy? policy=null,IndependentExportOwner? restrictedOwner=null)
{
    private static ServiceExeption Denied()=>new("درخواست خروجی گزارش معتبر نیست یا در دسترس نیست.");
    private readonly IndependentExportQueuePolicy capacity=(policy??new IndependentExportQueuePolicy()).Validate();
    private IQueryable<IndependentExportJobRow> AllRows=>db.IndependentExportJob.AsNoTracking();
    // A localhost worker may only claim, recover, mutate and clean its exact
    // operator-selected owner. Capacity is still counted across the database.
    private IQueryable<IndependentExportJobRow> Rows=>restrictedOwner==null?AllRows:
        AllRows.Where(x=>x.UserGuid==restrictedOwner.User&&x.RoleGuid==restrictedOwner.Role&&x.OrganizationGuid==restrictedOwner.Organization);
    private IQueryable<IndependentExportJobRow> Active=>AllRows.Where(x=>x.Status=="Queued"||x.Status=="Running");
    private IQueryable<IndependentExportJobRow> Running=>AllRows.Where(x=>x.Status=="Running");

    private IQueryable<IndependentExportJobRow> Owned(IndependentExportOwner owner)
        =>Rows.Where(x=>x.UserGuid==owner.User&&x.RoleGuid==owner.Role&&x.OrganizationGuid==owner.Organization);

    private async Task<IndependentExportJob?> FindRetry(IndependentExportJobRequest request,CancellationToken ct)
    {
        var row=await Owned(request.Owner).SingleOrDefaultAsync(x=>x.IdempotencyKey==request.IdempotencyKey,ct);
        if(row==null)return null;
        var job=IndependentExportJobRowMapper.FromRow(row);
        if(!job.Request.MatchesRetry(request))throw Denied();
        return job;
    }

    private static bool UniqueViolation(DbUpdateException ex)
        =>ex.InnerException is SqlException {Number:2601 or 2627}||
          ex.InnerException is PostgresException {SqlState:"23505"};

    private static bool SerializationConflict(Exception ex)
        =>ex is SqlException {Number:1205}||
          ex is PostgresException {SqlState:"40001" or "40P01"}||
          // EF's non-retrying SQL Server execution strategy can wrap the
          // DbUpdateException in InvalidOperationException. Unwrap only known
          // EF wrappers and require an explicit transaction-abort code.
          ((ex is DbUpdateException or InvalidOperationException)&&
           ex.InnerException is Exception inner&&SerializationConflict(inner));

    public async Task<IndependentExportJob> Enqueue(IndependentExportJobRequest request,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if(restrictedOwner!=null&&request.Owner!=restrictedOwner)throw Denied();
        // Retry only known aborted transactions, never an unknown commit outcome.
        for(var attempt=0;;attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try{return await EnqueueOnce(request,ct);}
            catch(DbUpdateException ex) when(UniqueViolation(ex))
            {
                var winner=await FindRetry(request,ct);
                if(winner!=null)return winner;
                throw;
            }
            catch(Exception ex) when(SerializationConflict(ex)&&attempt<7)
            {
                await Task.Delay(TimeSpan.FromMilliseconds(20*(attempt+1)+Random.Shared.Next(20)),ct);
            }
        }
    }

    private async Task<IndependentExportJob> EnqueueOnce(IndependentExportJobRequest request,CancellationToken ct)
    {
        await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
        // Exact retries must work even when the queue is at capacity.
        var existing=await FindRetry(request,ct);
        if(existing!=null){await tx.CommitAsync(ct);return existing;}
        if(await Active.CountAsync(ct)>=capacity.MaxActive||
            await Active.CountAsync(x=>x.OrganizationGuid==request.Owner.Organization,ct)>=capacity.MaxActivePerOrganization)
            throw new ServiceExeption("ظرفیت صف خروجی گزارش تکمیل است؛ بعداً دوباره تلاش کنید.");
        var job=IndependentExportJob.Enqueue(request,clock.GetUtcNow());
        var row=IndependentExportJobRowMapper.ToRow(job);
        db.IndependentExportJob.Add(row);
        try
        {
            await db.SaveChangesAsync(ct);
            await tx.CommitAsync(ct);
            return job;
        }
        finally{db.Entry(row).State=EntityState.Detached;}
    }

    public async Task<IndependentExportJob?> Find(IndependentExportOwner owner,Guid id,CancellationToken ct=default)
    {
        var row=await Owned(owner).SingleOrDefaultAsync(x=>x.GUID==id,ct);
        return row==null?null:IndependentExportJobRowMapper.FromRow(row);
    }

    public const int HistoryPageSize=10;
    public const int HistoryMaxPage=100;

    // Discover only IDs of this exact owner/report. Frozen inputs and other
    // sensitive fields are loaded one at a time for current authorization.
    // Stable ordering for a static inventory, bounded offset for live inserts.
    public async Task<IReadOnlyList<Guid>> HistoryCandidates(IndependentExportOwner owner,Guid report,
        int page,CancellationToken ct=default)
    {
        if(owner==null||owner.User==Guid.Empty||owner.Role==Guid.Empty||owner.Organization==Guid.Empty||
            report==Guid.Empty||page is <1 or >HistoryMaxPage)throw Denied();
        return await Owned(owner).Where(x=>x.ReportGuid==report)
            .OrderByDescending(x=>x.CreatedUtcTicks).ThenByDescending(x=>x.GUID)
            .Skip((page-1)*HistoryPageSize).Take(HistoryPageSize+1).Select(x=>x.GUID).ToListAsync(ct);
    }

    // Only the winner of the revision CAS may proceed. Return null on a lost race;
    // scheduler can poll again. No database lock is held during rendering.
    public async Task<IndependentExportJob?> Claim(TimeSpan duration,int maxAttempts,CancellationToken ct=default)
    {
        if(duration<TimeSpan.FromSeconds(1)||duration>TimeSpan.FromMinutes(30)||maxAttempts is <1 or >10)throw Denied();
        try
        {
            await using var tx=await db.Database.BeginTransactionAsync(System.Data.IsolationLevel.Serializable,ct);
            var running=Running;
            if(await running.CountAsync(ct)>=capacity.MaxRunning)return null;
            var now=clock.GetUtcNow();
            // Count expired running leases until recovery commits; skip saturated
            // organizations so their oldest queued job cannot block other tenants.
            var row=await Rows.Where(x=>x.Status=="Queued"&&x.Attempts<maxAttempts&&x.UpdatedUtcTicks<=now.UtcTicks&&
                    running.Count(r=>r.OrganizationGuid==x.OrganizationGuid)<capacity.MaxRunningPerOrganization)
                .OrderBy(x=>x.CreatedUtcTicks).ThenBy(x=>x.GUID).FirstOrDefaultAsync(ct);
            if(row==null)return null;
            var current=IndependentExportJobRowMapper.FromRow(row);
            var next=current.Claim(clock.GetUtcNow(),duration,maxAttempts);
            if(!await Write(current,next,ct))return null;
            await tx.CommitAsync(ct);
            return next;
        }
        catch(Exception ex) when(SerializationConflict(ex))
        {
            // Poll again with a fresh transaction; never return an uncommitted claim.
            return null;
        }
    }

    // Re-read and compare the expected revision. Do not retry mutations against
    // a newer lease/revision automatically, even when the owner is unchanged.
    public Task<IndependentExportJob?> Renew(Guid id,long revision,Guid lease,TimeSpan duration,CancellationToken ct=default)
        =>Mutate(id,revision,(job,now)=>job.Renew(lease,now,duration),ct);
    public Task<IndependentExportJob?> Complete(Guid id,long revision,Guid lease,IndependentExportArtifact artifact,CancellationToken ct=default)
        =>Mutate(id,revision,(job,now)=>job.Complete(lease,now,artifact),ct);
    public Task<IndependentExportJob?> Fail(Guid id,long revision,Guid lease,CancellationToken ct=default)
        =>Mutate(id,revision,(job,now)=>job.Fail(lease,now),ct);
    public async Task<IndependentExportJob?> Cancel(IndependentExportOwner owner,Guid id,long revision,CancellationToken ct=default)
    {
        var job=await Find(owner,id,ct);
        if(job==null||job.Revision!=revision)return null;
        var next=job.Cancel(owner,clock.GetUtcNow());
        return ReferenceEquals(next,job)||await Write(job,next,ct)?next:null;
    }

    // Persist the irreversible expiry tombstone before removing any bytes.
    // Retain the row and scoped idempotency key; cleanup can be retried.
    public async Task<IndependentExportJob?> Expire(IndependentExportOwner owner,Guid id,long revision,
        TimeSpan retention,CancellationToken ct=default)
    {
        if(retention<=TimeSpan.Zero)throw Denied();
        var job=await Find(owner,id,ct);
        if(job==null||job.Revision!=revision)return null;
        if(job.Status==IndependentExportJobStatus.Expired)return job;
        var now=clock.GetUtcNow();
        if(job.Status is not (IndependentExportJobStatus.Succeeded or IndependentExportJobStatus.Failed or IndependentExportJobStatus.Cancelled)||
            now-job.Updated<retention)return null;
        var next=job.Expire(now,retention);
        return await Write(job,next,ct)?next:null;
    }

    // Internal maintenance discovery. Page by the database's own ordering,
    // including the unique tie breaker; never compare UUID order in memory.
    public async Task<IReadOnlyList<IndependentExportMaintenanceItem>> DiscoverMaintenance(
        DateTimeOffset terminalCutoff,DateTimeOffset expiredCutoff,IndependentExportMaintenanceCursor? after,
        int batchSize,CancellationToken ct=default)
    {
        if(batchSize is <1 or >256)throw Denied();
        var terminalTicks=terminalCutoff.UtcTicks;
        var expiredTicks=expiredCutoff.UtcTicks;
        var query=Rows.Where(x=>((x.Status=="Succeeded"||x.Status=="Failed"||x.Status=="Cancelled")&&
                x.UpdatedUtcTicks<=terminalTicks)||(x.Status=="Expired"&&x.UpdatedUtcTicks<=expiredTicks));
        if(after!=null)
        {
            var ticks=after.UpdatedUtcTicks;var id=after.Id;
            if(ticks<0||id==Guid.Empty)throw Denied();
            query=query.Where(x=>x.UpdatedUtcTicks>ticks||(x.UpdatedUtcTicks==ticks&&x.GUID.CompareTo(id)>0));
        }
        // Do not load frozen input JSON for every candidate. Reload the exact
        // owner-scoped record when applying a mutation or filesystem operation.
        return await query.OrderBy(x=>x.UpdatedUtcTicks).ThenBy(x=>x.GUID).Take(batchSize)
            .Select(x=>new IndependentExportMaintenanceItem(x.GUID,new IndependentExportOwner(
                x.UserGuid,x.RoleGuid,x.OrganizationGuid),x.Revision,x.Status=="Expired",x.UpdatedUtcTicks))
            .ToListAsync(ct);
    }

    public async Task<IndependentExportJob?> RecoverOne(int maxAttempts,CancellationToken ct=default)
    {
        if(maxAttempts is <1 or >10)throw Denied();
        var now=clock.GetUtcNow();
        var row=await Rows.Where(x=>x.Status=="Running"&&x.LeaseUntilUtcTicks<=now.UtcTicks)
            .OrderBy(x=>x.LeaseUntilUtcTicks).ThenBy(x=>x.GUID).FirstOrDefaultAsync(ct);
        if(row==null)return null;
        var current=IndependentExportJobRowMapper.FromRow(row);
        var next=current.Recover(clock.GetUtcNow(),maxAttempts);
        return await Write(current,next,ct)?next:null;
    }

    private async Task<IndependentExportJob?> Mutate(Guid id,long revision,
        Func<IndependentExportJob,DateTimeOffset,IndependentExportJob> transition,CancellationToken ct)
    {
        var row=await Rows.SingleOrDefaultAsync(x=>x.GUID==id&&x.Revision==revision,ct);
        if(row==null)return null;
        var current=IndependentExportJobRowMapper.FromRow(row);
        var next=transition(current,clock.GetUtcNow());
        return await Write(current,next,ct)?next:null;
    }

    private async Task<bool> Write(IndependentExportJob current,IndependentExportJob next,CancellationToken ct)
    {
        if(current.Id!=next.Id||!ReferenceEquals(current.Request,next.Request)||next.Revision!=current.Revision+1)throw Denied();
        var row=IndependentExportJobRowMapper.ToRow(next);
        var changed=await Rows.Where(x=>x.GUID==current.Id&&x.Revision==current.Revision)
            .ExecuteUpdateAsync(set=>set
                .SetProperty(x=>x.Status,row.Status).SetProperty(x=>x.Revision,row.Revision)
                .SetProperty(x=>x.Attempts,row.Attempts).SetProperty(x=>x.Lease,row.Lease)
                .SetProperty(x=>x.LeaseUntilUtcTicks,row.LeaseUntilUtcTicks)
                .SetProperty(x=>x.UpdatedUtcTicks,row.UpdatedUtcTicks)
                .SetProperty(x=>x.ArtifactLength,row.ArtifactLength).SetProperty(x=>x.ArtifactSha256,row.ArtifactSha256),ct);
        return changed==1;
    }
}
