using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentExportJobRepositoryTests
{
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private static readonly TimeSpan Duration=TimeSpan.FromSeconds(30);
    private static IndependentExportJobRequest Request(IndependentExportOwner? owner=null,Guid? key=null)
        =>IndependentExportJobRequest.Freeze(owner??new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid()),
            Guid.NewGuid(),Guid.NewGuid(),new string('a',64),"xlsx",key??Guid.NewGuid(),null);
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Value=Now;
        public override DateTimeOffset GetUtcNow()=>Value;
    }

    [Fact]
    public void ReadsAndValidatesInternalQueuePolicy()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:MaxActive"]="20",["ReportExport:Jobs:MaxActivePerOrganization"]="5",
            ["ReportExport:Jobs:MaxRunning"]="4",["ReportExport:Jobs:MaxRunningPerOrganization"]="1"
        }).Build();
        Assert.Equal(new IndependentExportQueuePolicy(20,5,4,1),IndependentExportQueuePolicy.Load(config));
        Assert.Throws<ServiceExeption>(()=>new IndependentExportQueuePolicy(3,4,2,1).Validate());
        Assert.Throws<ServiceExeption>(()=>new IndependentExportQueuePolicy(3,2,2,3).Validate());
        Assert.Throws<ServiceExeption>(()=>new IndependentExportQueuePolicy(3,2,0,1).Validate());
    }

    [Fact]
    public void RehydratesExactRequestAndRejectsInconsistentStoredState()
    {
        var job=IndependentExportJob.Enqueue(Request(),Now).Claim(Now,Duration,2);
        var row=IndependentExportJobRowMapper.ToRow(job);
        var restored=IndependentExportJobRowMapper.FromRow(row);
        Assert.Equal(job.Id,restored.Id);
        Assert.True(job.Request.MatchesRetry(restored.Request));
        Assert.Equal(job.Lease,restored.Lease);
        Assert.Equal(job.LeaseUntil,restored.LeaseUntil);
        Assert.Equal(job.Revision,restored.Revision);
        row.Fingerprint=new string('b',64);
        Assert.Throws<ServiceExeption>(()=>IndependentExportJobRowMapper.FromRow(row));
        row=IndependentExportJobRowMapper.ToRow(job);row.Lease=null;
        Assert.Throws<ServiceExeption>(()=>IndependentExportJobRowMapper.FromRow(row));
        row=IndependentExportJobRowMapper.ToRow(job);row.InputsJson="[ ]";
        Assert.Throws<ServiceExeption>(()=>IndependentExportJobRowMapper.FromRow(row));
        row=IndependentExportJobRowMapper.ToRow(job);row.Status="1";
        Assert.Throws<ServiceExeption>(()=>IndependentExportJobRowMapper.FromRow(row));
    }

    [Fact]
    public async Task ConcurrentSqlEnqueueClaimRecoveryAndCancellationFenceStaleWriters()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptJobRepo_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog=database;
            await using(var con=new SqlConnection(builder.ConnectionString))
            {
                await con.OpenAsync();
                await con.ExecuteAsync("CREATE TABLE dbo.IndependentReportDesign(GUID uniqueidentifier NOT NULL PRIMARY KEY); CREATE TABLE dbo.IndependentReportLayout(GUID uniqueidentifier NOT NULL PRIMARY KEY);");
                await con.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36E6b-export-job.sql")));
            }
            var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(builder.ConnectionString).Options;
            var clock=new Clock();
            async Task<T> Run<T>(Func<IndependentExportJobRepository,Task<T>> action,IndependentExportQueuePolicy? policy=null,IndependentExportOwner? restriction=null)
            {
                await using var db=new ApplicationDbContext(options,null!);
                return await action(new(db,clock,policy,restriction));
            }
            var request=Request();
            var results=await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Run(r=>r.Enqueue(request))));
            Assert.All(results,x=>Assert.Equal(results[0].Id,x.Id));
            var id=results[0].Id;
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Enqueue(Request(request.Owner,request.IdempotencyKey))));
            var other=request.Owner with{Organization=Guid.NewGuid()};
            Assert.Null(await Run(r=>r.Find(other,id)));
            Assert.Null(await Run(r=>r.Cancel(other,id,1)));
            var claims=await Task.WhenAll(Enumerable.Range(0,6).Select(_=>Run(r=>r.Claim(Duration,2))));
            var first=Assert.Single(claims.OfType<IndependentExportJob>());
            Assert.Equal(id,first.Id);
            Assert.Equal(2L,first.Revision);
            clock.Value=Now.AddSeconds(15);
            var renewed=await Run(r=>r.Renew(id,first.Revision,first.Lease!.Value,Duration));
            Assert.NotNull(renewed);
            Assert.Null(await Run(r=>r.Fail(id,first.Revision,first.Lease!.Value)));
            clock.Value=Now.AddSeconds(45);
            var recovered=await Run(r=>r.RecoverOne(2));
            Assert.Equal(IndependentExportJobStatus.Queued,recovered!.Status);
            var second=await Run(r=>r.Claim(Duration,2));
            Assert.NotNull(second);
            Assert.NotEqual(first.Lease,second.Lease);
            Assert.Null(await Run(r=>r.Complete(id,renewed!.Revision,first.Lease!.Value,new(10,new string('c',64)))));
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Fail(id,second.Revision,first.Lease!.Value)));
            var cancelled=await Run(r=>r.Cancel(request.Owner,id,second.Revision));
            Assert.Equal(IndependentExportJobStatus.Cancelled,cancelled!.Status);
            Assert.Null(await Run(r=>r.Complete(id,second.Revision,second.Lease!.Value,new(10,new string('c',64)))));
            var reopened=await Run(r=>r.Find(request.Owner,id));
            Assert.Equal(cancelled.Revision,reopened!.Revision);
            Assert.Null(reopened.Artifact);
            Assert.Null(reopened.Lease);
            Assert.Null(await Run(r=>r.Claim(Duration,2)));

            var next=await Run(r=>r.Enqueue(Request(other,request.IdempotencyKey)));
            var active=await Run(r=>r.Claim(Duration,2));
            Assert.Equal(next.Id,active!.Id);
            var done=await Run(r=>r.Complete(active.Id,active.Revision,active.Lease!.Value,new(20,new string('d',64))));
            Assert.Equal(IndependentExportJobStatus.Succeeded,done!.Status);
            Assert.Equal(done.Artifact,(await Run(r=>r.Find(other,next.Id)))!.Artifact);

            // The local worker can only process its configured owner even when
            // the same real metadata catalog already has other users' jobs.
            var foreign=await Run(r=>r.Enqueue(Request(other)));
            var localJob=await Run(r=>r.Enqueue(Request(request.Owner)),restriction:request.Owner);
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Enqueue(Request(other)),restriction:request.Owner));
            Assert.Null(await Run(r=>r.Find(other,foreign.Id),restriction:request.Owner));
            var localClaim=await Run(r=>r.Claim(Duration,2),restriction:request.Owner);
            Assert.Equal(localJob.Id,localClaim!.Id);
            Assert.Equal(IndependentExportJobStatus.Cancelled,
                (await Run(r=>r.Cancel(request.Owner,localJob.Id,localClaim.Revision),restriction:request.Owner))!.Status);
            Assert.Null(await Run(r=>r.Claim(Duration,2),restriction:request.Owner));
            var foreignClaim=await Run(r=>r.Claim(Duration,2));
            Assert.Equal(foreign.Id,foreignClaim!.Id);
            clock.Value=clock.Value+Duration+TimeSpan.FromSeconds(1);
            Assert.Null(await Run(r=>r.RecoverOne(2),restriction:request.Owner));
            Assert.Null(await Run(r=>r.Fail(foreign.Id,foreignClaim.Revision,foreignClaim.Lease!.Value),restriction:request.Owner));
            Assert.Equal(IndependentExportJobStatus.Running,(await Run(r=>r.Find(other,foreign.Id)))!.Status);
            var discovery=await Run(r=>r.DiscoverMaintenance(clock.Value,clock.Value,null,100),restriction:request.Owner);
            Assert.All(discovery,x=>Assert.Equal(request.Owner,x.Owner));
            await Run(r=>r.Cancel(other,foreign.Id,foreignClaim.Revision));

            // Distinct requests compete for a real transactional capacity budget.
            var policy=new IndependentExportQueuePolicy(3,2,2,1);
            var candidates=Enumerable.Range(0,6).Select(_=>Request(request.Owner)).ToArray();
            var admissions=await Task.WhenAll(candidates.Select(async input=>{
                try{return await Run(r=>r.Enqueue(input),policy);}
                catch(ServiceExeption){return null;}
            }));
            var accepted=admissions.OfType<IndependentExportJob>().ToArray();
            Assert.Equal(2,accepted.Length);
            await Run(r=>r.Enqueue(Request(other)),policy);
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Enqueue(Request()),policy));
            Assert.Equal(accepted[0].Id,(await Run(r=>r.Enqueue(accepted[0].Request),policy)).Id);
            // Oldest saturated organization must not prevent another organization from running.
            var firstClaim=await Run(r=>r.Claim(Duration,2),policy);
            Assert.NotNull(firstClaim);
            var parallel=await Task.WhenAll(Enumerable.Range(0,5).Select(_=>Run(r=>r.Claim(Duration,2),policy)));
            var secondClaim=Assert.Single(parallel.OfType<IndependentExportJob>());
            Assert.NotEqual(firstClaim.Request.Owner.Organization,secondClaim.Request.Owner.Organization);
            Assert.Null(await Run(r=>r.Claim(Duration,2),policy));
            var orgJob=new[]{firstClaim,secondClaim}.Single(x=>x.Request.Owner.Organization==request.Owner.Organization);
            var freed=await Run(r=>r.Cancel(request.Owner,orgJob.Id,orgJob.Revision),policy);
            Assert.NotNull(freed);
            var remaining=await Run(r=>r.Claim(Duration,2),policy);
            Assert.NotNull(remaining);
            Assert.Equal(request.Owner.Organization,remaining.Request.Owner.Organization);
            Assert.Null(await Run(r=>r.Claim(Duration,2),policy));
            var globalAdmissions=await Task.WhenAll(Enumerable.Range(0,5).Select(async _=>{
                try{return await Run(r=>r.Enqueue(Request()),policy);}
                catch(ServiceExeption){return null;}
            }));
            Assert.Equal(IndependentExportJobStatus.Queued,Assert.Single(globalAdmissions.OfType<IndependentExportJob>()).Status);
            await using var verify=new ApplicationDbContext(options,null!);
            Assert.Equal(3,await verify.IndependentExportJob.CountAsync(x=>x.Status=="Queued"||x.Status=="Running"));
            Assert.Equal(2,await verify.IndependentExportJob.CountAsync(x=>x.Status=="Running"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
