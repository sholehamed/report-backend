using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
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
            async Task<T> Run<T>(Func<IndependentExportJobRepository,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                return await action(new(db,clock));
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
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
