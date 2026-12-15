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

public sealed class IndependentExportArtifactCoordinatorTests
{
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Value=Now;
        public override DateTimeOffset GetUtcNow()=>Value;
    }

    // Test-only authorization contract probe. No registration or production
    // identity emulation; the real adapter is a separate acceptance gate.
    private sealed class AccessProbe:IIndependentExportAccess
    {
        public int Calls;
        public Func<IndependentExportJobRequest,IndependentExportAccessOperation,int,Task>? Check;
        public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,
            CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Check?.Invoke(request,operation,++Calls)??Task.CompletedTask;
        }
    }

    private sealed class CallerProbe(IndependentExportOwner owner):IIndependentExportAuthenticatedCaller
    {
        public IndependentExportOwner? Owner=owner;
        public Task<IndependentExportOwner?> Resolve(CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Owner);
        }
    }

    private sealed class ManagementScope(IIndependentExportAccess access):IIndependentExportJobScope
    {
        public bool Disposed;
        public IIndependentExportAccess Access=>Disposed?throw new ObjectDisposedException(nameof(ManagementScope)):access;
        public IIndependentExportRenderer Renderer=>throw new InvalidOperationException("Management must not render.");
        public ValueTask DisposeAsync(){Disposed=true;return ValueTask.CompletedTask;}
    }

    private sealed class ManagementFactory(IIndependentExportAccess access):IIndependentExportJobScopeFactory
    {
        public List<ManagementScope> Opened {get;}=new();
        public Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            var scope=new ManagementScope(access);Opened.Add(scope);
            return Task.FromResult<IIndependentExportJobScope>(scope);
        }
    }

    [Fact]
    public async Task PrivateCandidatesRequireDurableSuccessAndCurrentAccessAtBothBoundaries()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptJobArtifact_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-artifact-coordinator-").FullName;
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
                ["ReportExport:Jobs:Storage:Root"]=root
            }).Build();
            var clock=new Clock();
            var storage=new IndependentExportArtifactStorage(config,clock);
            var access=new AccessProbe();
            async Task<T> Run<T>(Func<IndependentExportJobRepository,IndependentExportArtifactCoordinator,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                var repo=new IndependentExportJobRepository(db,clock);
                return await action(repo,new(repo,storage,access,clock));
            }
            var owner=new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
            IndependentExportJobRequest Request()=>IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),Guid.NewGuid(),
                new string('a',64),"pdf",Guid.NewGuid(),null);
            var request=Request();
            await Run((r,c)=>r.Enqueue(request));
            var running=await Run((r,c)=>r.Claim(TimeSpan.FromSeconds(30),2));
            Assert.NotNull(running);
            async Task<IndependentExportJob> Complete(IndependentExportJob job)
            {
                using var bytes=new MemoryStream(new byte[]{1,2,3});
                return await Run((r,c)=>c.CompleteFromStream(owner,job.Id,job.Revision,job.Lease!.Value,bytes));
            }

            // Initial denial leaves no file; no operation on the wrong owner.
            access.Check=(req,op,n)=>throw new ServiceExeption("fixture denied");
            await Assert.ThrowsAsync<ServiceExeption>(()=>Complete(running));
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
            var other=owner with{Organization=Guid.NewGuid()};
            using(var bytes=new MemoryStream(new byte[]{1}))
                await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.CompleteFromStream(other,running.Id,running.Revision,running.Lease!.Value,bytes)));

            // Revocation at the second authorization check leaves a private
            // candidate but no success row and no downloadable stream.
            access.Calls=0;
            access.Check=(req,op,n)=>{
                Assert.True(req.MatchesRetry(request));Assert.Equal(IndependentExportAccessOperation.Publish,op);
                if(n==2)throw new ServiceExeption("fixture revoked");
                return Task.CompletedTask;
            };
            await Assert.ThrowsAsync<ServiceExeption>(()=>Complete(running));
            Assert.Equal(2,access.Calls);
            Assert.Single(Directory.GetFiles(root,"*.artifact",SearchOption.AllDirectories));
            Assert.Equal(IndependentExportJobStatus.Running,(await Run((r,c)=>r.Find(owner,running.Id)))!.Status);
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.OpenCompleted(owner,running.Id)));

            // Explicitly allowed retry of the same bytes completes durably.
            access.Calls=0;
            access.Check=(req,op,n)=>{
                Assert.True(req.MatchesRetry(request));Assert.Equal(IndependentExportAccessOperation.Publish,op);
                return Task.CompletedTask;
            };
            var done=await Complete(running);
            Assert.Equal(2,access.Calls);
            Assert.Equal(IndependentExportJobStatus.Succeeded,done.Status);
            Assert.Equal(done.Artifact,(await Run((r,c)=>r.Find(owner,done.Id)))!.Artifact);

            access.Calls=0;
            access.Check=(req,op,n)=>{
                Assert.Equal(IndependentExportAccessOperation.Download,op);
                if(n==2)throw new ServiceExeption("fixture download revoked");
                return Task.CompletedTask;
            };
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.OpenCompleted(owner,done.Id)));
            Assert.Equal(2,access.Calls);
            access.Check=null;
            await using(var stream=await Run((r,c)=>c.OpenCompleted(owner,done.Id)))
            {
                using var copy=new MemoryStream();
                await stream.CopyToAsync(copy);
                Assert.Equal(new byte[]{1,2,3},copy.ToArray());
            }
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.OpenCompleted(other,done.Id)));

            // Internal management never takes owner from its caller's payload.
            var caller=new CallerProbe(owner);
            var factory=new ManagementFactory(access);
            async Task<T> Manage<T>(Func<IndependentExportJobManagement,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                return await action(new(new IndependentExportJobRepository(db,clock),storage,factory,caller,config,clock));
            }
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Status(done.Id)));
            Assert.Empty(factory.Opened);
            config["ReportExport:Jobs:Enabled"]="true";
            config["ReportExport:Jobs:Management:Enabled"]="true";
            caller.Owner=null;
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Status(done.Id)));
            caller.Owner=other;
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Status(done.Id)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Download(done.Id)));
            Assert.Empty(factory.Opened);
            caller.Owner=owner;
            var view=await Manage(m=>m.Status(done.Id));
            Assert.Equal("Succeeded",view.Status);
            Assert.Equal(done.Revision,view.Revision);
            Assert.True(view.CanDownload);
            Assert.True(Assert.Single(factory.Opened).Disposed);
            await using(var downloaded=await Manage(m=>m.Download(done.Id)))
            {
                Assert.Equal(1,downloaded.ReadByte());
                Assert.Equal(2,downloaded.ReadByte());
                Assert.Equal(3,downloaded.ReadByte());
            }
            access.Calls=0;
            access.Check=(req,op,n)=>{
                if(n==2)caller.Owner=other;
                return Task.CompletedTask;
            };
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Download(done.Id)));
            caller.Owner=owner;
            access.Check=null;
            var cancellable=await Run((r,c)=>r.Enqueue(Request()));
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Cancel(cancellable.Id,cancellable.Revision+1)));
            caller.Owner=other;
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Cancel(cancellable.Id,cancellable.Revision)));
            caller.Owner=owner;
            access.Check=(req,op,n)=>throw new ServiceExeption("fixture revoked");
            await Assert.ThrowsAsync<ServiceExeption>(()=>Manage(m=>m.Cancel(cancellable.Id,cancellable.Revision)));
            Assert.Equal(IndependentExportJobStatus.Queued,(await Run((r,c)=>r.Find(owner,cancellable.Id)))!.Status);
            access.Check=null;
            var cancelledView=await Manage(m=>m.Cancel(cancellable.Id,cancellable.Revision));
            Assert.Equal("Cancelled",cancelledView.Status);
            Assert.False(cancelledView.CanDownload);
            Assert.All(factory.Opened,s=>Assert.True(s.Disposed));

            // Cancellation by another context while staging is being finalized
            // must win over the stale completion attempt.
            await Run((r,c)=>r.Enqueue(Request()));
            var next=await Run((r,c)=>r.Claim(TimeSpan.FromSeconds(30),2));
            Assert.NotNull(next);
            access.Calls=0;
            access.Check=async(req,op,n)=>{
                if(n==2)Assert.NotNull(await Run((r,c)=>r.Cancel(owner,next.Id,next.Revision)));
            };
            await Assert.ThrowsAsync<ServiceExeption>(()=>Complete(next));
            Assert.Equal(IndependentExportJobStatus.Cancelled,(await Run((r,c)=>r.Find(owner,next.Id)))!.Status);
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.OpenCompleted(owner,next.Id)));

            // Expiry during download verification must dispose the opened
            // stream and refuse to return it to the caller.
            clock.Value=Now.AddHours(2);
            access.Calls=0;
            access.Check=async(req,op,n)=>{
                if(n==2)Assert.NotNull(await Run((r,c)=>r.Expire(owner,done.Id,done.Revision,TimeSpan.FromHours(1))));
            };
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run((r,c)=>c.OpenCompleted(owner,done.Id)));
            Assert.Equal(IndependentExportJobStatus.Expired,(await Run((r,c)=>r.Find(owner,done.Id)))!.Status);
        }
        finally
        {
            Directory.Delete(root,true);
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
