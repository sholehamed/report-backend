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
public sealed class IndependentExportJobRepository(ApplicationDbContext db,TimeProvider clock)
{
    private static ServiceExeption Denied()=>new("درخواست خروجی گزارش معتبر نیست یا در دسترس نیست.");
    private IQueryable<IndependentExportJobRow> Rows=>db.IndependentExportJob.AsNoTracking();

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

    public async Task<IndependentExportJob> Enqueue(IndependentExportJobRequest request,CancellationToken ct=default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var existing=await FindRetry(request,ct);
        if(existing!=null)return existing;
        var job=IndependentExportJob.Enqueue(request,clock.GetUtcNow());
        var row=IndependentExportJobRowMapper.ToRow(job);
        db.IndependentExportJob.Add(row);
        try{await db.SaveChangesAsync(ct);return job;}
        catch(DbUpdateException ex) when(UniqueViolation(ex))
        {
            db.Entry(row).State=EntityState.Detached;
            var winner=await FindRetry(request,ct);
            if(winner!=null)return winner;
            throw;
        }
        finally{db.Entry(row).State=EntityState.Detached;}
    }

    public async Task<IndependentExportJob?> Find(IndependentExportOwner owner,Guid id,CancellationToken ct=default)
    {
        var row=await Owned(owner).SingleOrDefaultAsync(x=>x.GUID==id,ct);
        return row==null?null:IndependentExportJobRowMapper.FromRow(row);
    }

    // Only the winner of the revision CAS may proceed. Return null on a lost race;
    // scheduler can poll again. No database lock is held during rendering.
    public async Task<IndependentExportJob?> Claim(TimeSpan duration,int maxAttempts,CancellationToken ct=default)
    {
        if(duration<TimeSpan.FromSeconds(1)||duration>TimeSpan.FromMinutes(30)||maxAttempts is <1 or >10)throw Denied();
        var now=clock.GetUtcNow();
        var row=await Rows.Where(x=>x.Status=="Queued"&&x.Attempts<maxAttempts&&x.UpdatedUtcTicks<=now.UtcTicks)
            .OrderBy(x=>x.CreatedUtcTicks).ThenBy(x=>x.GUID).FirstOrDefaultAsync(ct);
        if(row==null)return null;
        var current=IndependentExportJobRowMapper.FromRow(row);
        var next=current.Claim(clock.GetUtcNow(),duration,maxAttempts);
        return await Write(current,next,ct)?next:null;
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
        var changed=await db.IndependentExportJob.Where(x=>x.GUID==current.Id&&x.Revision==current.Revision)
            .ExecuteUpdateAsync(set=>set
                .SetProperty(x=>x.Status,row.Status).SetProperty(x=>x.Revision,row.Revision)
                .SetProperty(x=>x.Attempts,row.Attempts).SetProperty(x=>x.Lease,row.Lease)
                .SetProperty(x=>x.LeaseUntilUtcTicks,row.LeaseUntilUtcTicks)
                .SetProperty(x=>x.UpdatedUtcTicks,row.UpdatedUtcTicks)
                .SetProperty(x=>x.ArtifactLength,row.ArtifactLength).SetProperty(x=>x.ArtifactSha256,row.ArtifactSha256),ct);
        return changed==1;
    }
}
