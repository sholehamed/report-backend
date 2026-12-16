using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentExportWorkerTests
{
    // Test-only contract probes; never registered as production services.
    private sealed class AccessProbe:IIndependentExportAccess
    {
        public bool DenyExecution;
        public List<IndependentExportAccessOperation> Operations {get;}=new();
        public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,
            CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            Operations.Add(operation);
            if(DenyExecution&&operation==IndependentExportAccessOperation.Execute)
                throw new ServiceExeption("fixture denied");
            return Task.CompletedTask;
        }
    }

    private sealed class RendererProbe(Func<CancellationToken,Task<Stream>> render):IIndependentExportRenderer
    {
        public Task<Stream> Render(IndependentExportJobRequest request,CancellationToken ct=default)=>render(ct);
    }

    private sealed class ScopeProbe(IIndependentExportAccess access,IIndependentExportRenderer renderer):IIndependentExportJobScope
    {
        public bool Disposed{get;private set;}
        public IIndependentExportAccess Access=>Disposed?throw new ObjectDisposedException(nameof(ScopeProbe)):access;
        public IIndependentExportRenderer Renderer=>Disposed?throw new ObjectDisposedException(nameof(ScopeProbe)):renderer;
        public ValueTask DisposeAsync()
        {
            Assert.False(Disposed);Disposed=true;return ValueTask.CompletedTask;
        }
    }

    private sealed class FactoryProbe(IIndependentExportAccess access,IIndependentExportRenderer renderer,
        List<ScopeProbe> opened):IIndependentExportJobScopeFactory
    {
        public Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.All(opened,s=>Assert.True(s.Disposed));
            var scope=new ScopeProbe(access,renderer);opened.Add(scope);
            return Task.FromResult<IIndependentExportJobScope>(scope);
        }
    }

    private sealed class StagingProbe(byte[] bytes,Func<CancellationToken,Task> firstRead):MemoryStream(bytes)
    {
        private bool started;
        public override async ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            if(!started){started=true;await firstRead(ct);}
            return await base.ReadAsync(buffer,ct);
        }
    }

    private sealed class HostedClock(DateTimeOffset initial):TimeProvider
    {
        private readonly long started=global::System.Diagnostics.Stopwatch.GetTimestamp();
        private long offset;
        public override DateTimeOffset GetUtcNow()=>initial+
            global::System.Diagnostics.Stopwatch.GetElapsedTime(started)+TimeSpan.FromTicks(Interlocked.Read(ref offset));
        public void Advance(TimeSpan amount)=>Interlocked.Add(ref offset,amount.Ticks);
    }

    [Fact]
    public async Task EnabledHostedRuntimeRecoversProcessesExpiresAndStopsWithRealSql()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptHostedExport_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-hosted-worker-").FullName;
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
            var clock=new HostedClock(new DateTimeOffset(2026,1,1,0,0,0,TimeSpan.Zero));
            var hostBuilder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{EnvironmentName=Environments.Production});
            hostBuilder.Configuration.AddInMemoryCollection(new Dictionary<string,string?>
            {
                ["ReportExport:Jobs:Enabled"]="true",
                ["ReportExport:Jobs:Storage:Enabled"]="true",
                ["ReportExport:Jobs:Storage:Root"]=root,
                ["ReportExport:Jobs:Renderer:Enabled"]="true",
                ["ReportExport:Jobs:Worker:Enabled"]="true",
                ["ReportExport:Jobs:Worker:PollSeconds"]="1",
                ["ReportExport:Jobs:Maintenance:Enabled"]="true",
                ["ReportExport:Jobs:Maintenance:PollSeconds"]="1",
                ["ReportExport:Jobs:RetentionHours"]="1",
                ["ReportExport:Jobs:CleanupGraceSeconds"]="30",
                ["ReportExport:Jobs:LeaseSeconds"]="30",
                ["ReportExport:Jobs:HeartbeatSeconds"]="1"
            });
            var access=new AccessProbe();
            var opened=new List<ScopeProbe>();
            var rendered=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var interrupted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            int renderCount=0;
            var renderer=new RendererProbe(async token=>
            {
                if(Interlocked.Increment(ref renderCount)==1)
                    return new MemoryStream(new byte[]{1,2,3});
                rendered.TrySetResult(true);
                try{await Task.Delay(Timeout.InfiniteTimeSpan,token);}
                catch(OperationCanceledException){interrupted.TrySetResult(true);throw;}
                throw new InvalidOperationException();
            });
            hostBuilder.Services.AddSingleton<TimeProvider>(clock);
            hostBuilder.Services.AddIndependentExportJobRuntime(options);
            // Test-only replacement; production composition still requires real
            // Identity and rendering dependencies. Metadata, storage, scheduling,
            // leases and maintenance are the concrete production implementations.
            hostBuilder.Services.AddScoped<IIndependentExportJobScopeFactory>(_=>new FactoryProbe(access,renderer,opened));
            hostBuilder.Services.AddIndependentExportJobHostedProcessing();
            using var host=hostBuilder.Build();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct=timeout.Token;
            async Task<T> Run<T>(Func<IndependentExportJobRepository,Task<T>> action)
            {
                await using var scope=host.Services.CreateAsyncScope();
                return await action(scope.ServiceProvider.GetRequiredService<IndependentExportJobRepository>());
            }
            var owner=new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
            IndependentExportJobRequest Request()=>IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),Guid.NewGuid(),
                new string('a',64),"pdf",Guid.NewGuid(),null);
            async Task<IndependentExportJob> Until(Guid id,IndependentExportJobStatus status)
            {
                while(true)
                {
                    ct.ThrowIfCancellationRequested();
                    var job=await Run(r=>r.Find(owner,id,ct));
                    if(job?.Status==status)return job;
                    await Task.Delay(100,ct);
                }
            }
            var storage=new IndependentExportArtifactStorage(hostBuilder.Configuration,clock);
            var old=await Run(r=>r.Enqueue(Request(),ct));
            var oldClaim=await Run(r=>r.Claim(TimeSpan.FromSeconds(30),3,ct));
            Assert.Equal(old.Id,oldClaim!.Id);
            using(var bytes=new MemoryStream(new byte[]{9}))
            {
                var artifact=await storage.Stage(oldClaim,oldClaim.Lease!.Value,bytes,ct);
                Assert.NotNull(await Run(r=>r.Complete(old.Id,oldClaim.Revision,oldClaim.Lease.Value,artifact,ct)));
            }
            var oldFolder=Path.Combine(root,owner.Organization.ToString("N"),old.Id.ToString("N"));
            Assert.Single(Directory.GetFiles(oldFolder,"*.artifact"));
            var queued=await Run(r=>r.Enqueue(Request(),ct));
            var abandoned=await Run(r=>r.Claim(TimeSpan.FromSeconds(30),3,ct));
            Assert.Equal(queued.Id,abandoned!.Id);
            clock.Advance(TimeSpan.FromHours(2));
            try
            {
                await host.StartAsync(ct);
                var done=await Until(queued.Id,IndependentExportJobStatus.Succeeded);
                Assert.Equal(2,done.Attempts);
                Assert.Null(done.Lease);
                await using(var download=await storage.Open(done,owner,ct))
                    Assert.Equal(1,download.ReadByte());
                var expired=await Until(old.Id,IndependentExportJobStatus.Expired);
                Assert.Null(expired.Artifact);
                Assert.Single(Directory.GetFiles(oldFolder,"*.artifact"));
                clock.Advance(TimeSpan.FromSeconds(31));
                while(Directory.GetFiles(oldFolder,"*.artifact").Length!=0)
                    await Task.Delay(100,ct);
                var stopJob=await Run(r=>r.Enqueue(Request(),ct));
                await rendered.Task.WaitAsync(ct);
                Assert.Equal(IndependentExportJobStatus.Running,(await Run(r=>r.Find(owner,stopJob.Id,ct)))!.Status);
                await host.StopAsync(ct);
                Assert.True(await interrupted.Task.WaitAsync(ct));
                var stopped=await Run(r=>r.Find(owner,stopJob.Id,ct));
                Assert.Equal(IndependentExportJobStatus.Running,stopped!.Status);
                Assert.Null(stopped.Artifact);
                Assert.Equal(2,opened.Count);
                Assert.All(opened,s=>Assert.True(s.Disposed));
                Assert.Empty(Directory.GetFiles(root,".stage-*",SearchOption.AllDirectories));
                // No host work remains. The durable interrupted lease can be
                // recovered in a fresh scope after its expiry.
                clock.Advance(TimeSpan.FromSeconds(31));
                var recovered=await Run(r=>r.RecoverOne(3,ct));
                Assert.Equal(stopJob.Id,recovered!.Id);
                Assert.Equal(IndependentExportJobStatus.Queued,recovered.Status);
            }
            finally
            {
                using var stopTimeout=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await host.StopAsync(stopTimeout.Token);
            }
        }
        finally
        {
            Directory.Delete(root,true);
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }

    [Fact]
    public async Task WorkerRenewsLeaseAndStopsOnCancellationWithoutPublishingStaleOutput()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptJobWorker_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-worker-").FullName;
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
                ["ReportExport:Jobs:LeaseSeconds"]="30",
                ["ReportExport:Jobs:HeartbeatSeconds"]="1"
            }).Build();
            var clock=TimeProvider.System;
            var storage=new IndependentExportArtifactStorage(config,clock);
            var access=new AccessProbe();
            var opened=new List<ScopeProbe>();
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(75));
            var ct=timeout.Token;
            async Task<T> Run<T>(Func<IndependentExportJobRepository,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                return await action(new(db,clock));
            }
            async Task<IndependentExportWorkerResult> Execute(IIndependentExportRenderer renderer,CancellationToken token)
            {
                await using var db=new ApplicationDbContext(options,null!);
                var repo=new IndependentExportJobRepository(db,clock);
                var factory=new FactoryProbe(access,renderer,opened);
                return await new IndependentExportWorker(repo,storage,factory,config,clock).RunOne(token);
            }
            var owner=new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
            IndependentExportJobRequest Request()=>IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),Guid.NewGuid(),
                new string('a',64),"pdf",Guid.NewGuid(),null);
            var first=await Run(r=>r.Enqueue(Request(),ct));
            long stageRevision=0;
            var produced=new StagingProbe(new byte[]{1,2,3},async token=>{
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                var before=await Run(r=>r.Find(owner,first.Id,deadline.Token));
                Assert.Equal(IndependentExportJobStatus.Running,before!.Status);
                Assert.Null(before.Artifact);
                while(true)
                {
                    var current=await Run(r=>r.Find(owner,first.Id,deadline.Token));
                    if(current!.Revision>before.Revision){stageRevision=current.Revision;break;}
                    await Task.Delay(50,deadline.Token);
                }
            });
            var success=await Execute(new RendererProbe(async token=>{
                // Wait for a real committed heartbeat while rendering.
                using var deadline=CancellationTokenSource.CreateLinkedTokenSource(token);
                deadline.CancelAfter(TimeSpan.FromSeconds(15));
                while(true)
                {
                    var current=await Run(r=>r.Find(owner,first.Id,deadline.Token));
                    if(current!.Revision>=3)break;
                    await Task.Delay(50,deadline.Token);
                }
                return produced;
            }),ct);
            Assert.Equal(IndependentExportWorkerResult.Succeeded,success);
            Assert.False(produced.CanRead);
            var done=await Run(r=>r.Find(owner,first.Id,ct));
            Assert.Equal(IndependentExportJobStatus.Succeeded,done!.Status);
            Assert.True(stageRevision>=4);
            Assert.True(done.Revision>stageRevision);
            Assert.Equal(new[]{IndependentExportAccessOperation.Execute,IndependentExportAccessOperation.Publish,
                IndependentExportAccessOperation.Publish},access.Operations);
            await using(var stream=await storage.Open(done,owner,ct))
                Assert.Equal(1,stream.ReadByte());

            var second=await Run(r=>r.Enqueue(Request(),ct));
            var started=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var cancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var runningWorker=Execute(new RendererProbe(async token=>{
                started.TrySetResult(true);
                try{await Task.Delay(Timeout.InfiniteTimeSpan,token);}
                catch(OperationCanceledException){cancelled.TrySetResult(true);throw;}
                throw new InvalidOperationException();
            }),ct);
            await started.Task.WaitAsync(ct);
            // A cancellation can lose a race to a heartbeat. Re-read and use
            // the new revision instead of overwriting newer durable metadata.
            while(true)
            {
                var current=await Run(r=>r.Find(owner,second.Id,ct));
                if(await Run(r=>r.Cancel(owner,second.Id,current!.Revision,ct))!=null)break;
            }
            Assert.Equal(IndependentExportWorkerResult.LeaseLost,await runningWorker.WaitAsync(ct));
            Assert.True(await cancelled.Task.WaitAsync(ct));
            var cancelledJob=await Run(r=>r.Find(owner,second.Id,ct));
            Assert.Equal(IndependentExportJobStatus.Cancelled,cancelledJob!.Status);
            Assert.Null(cancelledJob.Artifact);

            // Denial before rendering and renderer failures record a terminal
            // failure only for the current lease. No output is exposed.
            var denied=await Run(r=>r.Enqueue(Request(),ct));
            access.DenyExecution=true;
            bool renderCalled=false;
            Assert.Equal(IndependentExportWorkerResult.Failed,await Execute(new RendererProbe(token=>{
                renderCalled=true;return Task.FromResult<Stream>(new MemoryStream(new byte[]{4}));
            }),ct));
            Assert.False(renderCalled);
            Assert.Equal(IndependentExportJobStatus.Failed,(await Run(r=>r.Find(owner,denied.Id,ct)))!.Status);
            access.DenyExecution=false;
            var failed=await Run(r=>r.Enqueue(Request(),ct));
            Assert.Equal(IndependentExportWorkerResult.Failed,await Execute(new RendererProbe(token=>
                throw new IOException("fixture renderer failure")),ct));
            Assert.Equal(IndependentExportJobStatus.Failed,(await Run(r=>r.Find(owner,failed.Id,ct)))!.Status);

            // Cancellation during artifact copy must cancel the stream read,
            // join the heartbeat, and delete the provisional stage file.
            var stageJob=await Run(r=>r.Enqueue(Request(),ct));
            var copyStarted=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var copyCancelled=new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
            var blocked=new StagingProbe(new byte[]{7,8,9},async token=>{
                copyStarted.TrySetResult(true);
                try{await Task.Delay(Timeout.InfiniteTimeSpan,token);}
                catch(OperationCanceledException){copyCancelled.TrySetResult(true);throw;}
            });
            var copyingWorker=Execute(new RendererProbe(token=>Task.FromResult<Stream>(blocked)),ct);
            await copyStarted.Task.WaitAsync(ct);
            while(true)
            {
                var current=await Run(r=>r.Find(owner,stageJob.Id,ct));
                if(await Run(r=>r.Cancel(owner,stageJob.Id,current!.Revision,ct))!=null)break;
            }
            Assert.Equal(IndependentExportWorkerResult.LeaseLost,await copyingWorker.WaitAsync(ct));
            Assert.True(await copyCancelled.Task.WaitAsync(ct));
            Assert.False(blocked.CanRead);
            var cancelledCopy=await Run(r=>r.Find(owner,stageJob.Id,ct));
            Assert.Equal(IndependentExportJobStatus.Cancelled,cancelledCopy!.Status);
            Assert.Null(cancelledCopy.Artifact);
            Assert.Empty(Directory.GetFiles(root,".stage-*",SearchOption.AllDirectories));

            var stopped=await Run(r=>r.Enqueue(Request(),ct));
            using var host=CancellationTokenSource.CreateLinkedTokenSource(ct);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>Execute(new RendererProbe(token=>{
                host.Cancel();token.ThrowIfCancellationRequested();
                throw new InvalidOperationException();
            }),host.Token));
            var interrupted=await Run(r=>r.Find(owner,stopped.Id,ct));
            Assert.Equal(IndependentExportJobStatus.Running,interrupted!.Status);
            Assert.Null(interrupted.Artifact);
            Assert.Single(Directory.GetFiles(root,"*.artifact",SearchOption.AllDirectories));
            var openedBeforeIdle=opened.Count;
            Assert.Equal(IndependentExportWorkerResult.Idle,await Execute(new RendererProbe(token=>
                throw new InvalidOperationException("no queued job")),ct));
            Assert.Equal(6,openedBeforeIdle);
            Assert.Equal(openedBeforeIdle,opened.Count);
            Assert.All(opened,s=>Assert.True(s.Disposed));
        }
        finally
        {
            Directory.Delete(root,true);
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
