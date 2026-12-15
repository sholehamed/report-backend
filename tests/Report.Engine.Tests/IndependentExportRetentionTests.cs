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

public sealed class IndependentExportRetentionTests
{
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Value=Now;
        public override DateTimeOffset GetUtcNow()=>Value;
    }

    [Fact]
    public async Task DurableExpiryPrecedesScopedRetryableFilesystemCleanup()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptJobRetention_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-retention-").FullName;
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
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Jobs:Storage:Enabled"]="true",
                ["ReportExport:Jobs:Storage:Root"]=root,
                ["ReportExport:Jobs:RetentionHours"]="1",
                ["ReportExport:Jobs:CleanupGraceSeconds"]="30"
            }).Build();
            var clock=new Clock();
            var storage=new IndependentExportArtifactStorage(config,clock);
            async Task<T> Run<T>(Func<IndependentExportJobRepository,IndependentExportRetention,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                var repo=new IndependentExportJobRepository(db,clock);
                return await action(repo,new(repo,storage,config,clock));
            }
            var owner=new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
            var request=IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),Guid.NewGuid(),
                new string('a',64),"pdf",Guid.NewGuid(),null);
            var queued=await Run((r,m)=>r.Enqueue(request));
            var running=await Run((r,m)=>r.Claim(TimeSpan.FromSeconds(30),2));
            Assert.NotNull(running);
            Assert.Equal(queued.Id,running.Id);
            using var bytes=new MemoryStream(new byte[]{1,2,3});
            var artifact=await storage.Stage(running,running.Lease!.Value,bytes);
            Assert.Null(await Run((r,m)=>m.Expire(owner,running.Id,running.Revision)));
            Assert.Null(await Run((r,m)=>m.CleanExpired(owner,running.Id)));
            var done=await Run((r,m)=>r.Complete(running.Id,running.Revision,running.Lease.Value,artifact));
            Assert.NotNull(done);
            var folder=Path.Combine(root,owner.Organization.ToString("N"),done.Id.ToString("N"));
            var candidate=Path.Combine(folder,artifact.Sha256+".artifact");
            Assert.True(File.Exists(candidate));
            Assert.Null(await Run((r,m)=>m.Expire(owner,done.Id,done.Revision)));
            Assert.Null(await Run((r,m)=>m.CleanExpired(owner,done.Id)));
            // A crash can leave another valid candidate or a partial stage.
            var orphan=Path.Combine(folder,new string('b',64)+".artifact");
            var stage=Path.Combine(folder,".stage-"+running.Lease.Value.ToString("N")+"-"+Guid.NewGuid().ToString("N"));
            await File.WriteAllBytesAsync(orphan,new byte[]{4});
            await File.WriteAllBytesAsync(stage,new byte[]{5});
            var unknown=Path.Combine(folder,"operator-note.txt");
            await File.WriteAllTextAsync(unknown,"preserve");
            var other=owner with{Organization=Guid.NewGuid()};
            var otherFolder=Path.Combine(root,other.Organization.ToString("N"),done.Id.ToString("N"));
            Directory.CreateDirectory(otherFolder);
            var otherFile=Path.Combine(otherFolder,new string('c',64)+".artifact");
            await File.WriteAllBytesAsync(otherFile,new byte[]{6});
            clock.Value=Now.AddHours(1);
            Assert.Null(await Run((r,m)=>m.Expire(other,done.Id,done.Revision)));
            var attempts=await Task.WhenAll(Enumerable.Range(0,3).Select(_=>Run((r,m)=>m.Expire(owner,done.Id,done.Revision))));
            var expired=Assert.Single(attempts.OfType<IndependentExportJob>());
            Assert.Equal(IndependentExportJobStatus.Expired,expired.Status);
            Assert.Null(expired.Artifact);
            Assert.Equal(done.Revision+1,expired.Revision);
            Assert.True(File.Exists(candidate));
            Assert.Null(await Run((r,m)=>m.CleanExpired(owner,done.Id)));
            clock.Value=clock.Value.AddSeconds(30);
            Assert.Null(await Run((r,m)=>m.CleanExpired(other,done.Id)));
            var cleaned=await Run((r,m)=>m.CleanExpired(owner,done.Id));
            Assert.NotNull(cleaned);
            Assert.Equal(3,cleaned.Removed);
            Assert.Equal(1,cleaned.Deferred);
            Assert.False(cleaned.HasMore);
            Assert.False(File.Exists(candidate));Assert.False(File.Exists(stage));Assert.False(File.Exists(orphan));
            Assert.True(File.Exists(unknown));Assert.True(File.Exists(otherFile));
            var repeat=await Run((r,m)=>m.CleanExpired(owner,done.Id));
            Assert.Equal(0,repeat!.Removed);
            // A delayed writer may leave an orphan after a completed cleanup.
            await File.WriteAllBytesAsync(orphan,new byte[]{7});
            Assert.Equal(1,(await Run((r,m)=>m.CleanExpired(owner,done.Id)))!.Removed);
            var persisted=await Run((r,m)=>r.Find(owner,done.Id));
            Assert.Equal(IndependentExportJobStatus.Expired,persisted!.Status);
            Assert.Null(persisted.Artifact);
            await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Open(persisted,owner));
            var retry=await Run((r,m)=>r.Enqueue(request));
            Assert.Equal(done.Id,retry.Id);
            Assert.Equal(IndependentExportJobStatus.Expired,retry.Status);
        }
        finally
        {
            Directory.Delete(root,true);
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
