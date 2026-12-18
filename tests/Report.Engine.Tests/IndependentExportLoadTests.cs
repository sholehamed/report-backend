using System.Collections.Concurrent;
using System.Diagnostics;
using System.Security.Cryptography;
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
using Xunit.Abstractions;

namespace Report.Engine.Tests;

// This remains a four-worker concurrent load test, but unrelated databases
// and fixtures no longer contend for the shared SQL Server during its budget.
[CollectionDefinition("Independent export load",DisableParallelization=true)]
public sealed class IndependentExportLoadCollection { }

[Collection("Independent export load")]
public sealed class IndependentExportLoadTests(ITestOutputHelper output)
{
    private const int ArtifactBytes=16*1024*1024;

    // Generates output on demand: no full artifact allocated in RAM. This
    // isolates durable queue/lease/storage pressure from document layout CPU.
    private sealed class GeneratedStream(byte marker):Stream
    {
        private int remaining=ArtifactBytes;
        public override bool CanRead=>true;
        public override bool CanSeek=>false;
        public override bool CanWrite=>false;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override int Read(byte[] buffer,int offset,int count)=>ReadCore(buffer.AsSpan(offset,count));
        private int ReadCore(Span<byte> buffer)
        {
            var count=Math.Min(buffer.Length,remaining);
            buffer[..count].Fill(marker);remaining-=count;return count;
        }
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return ValueTask.FromResult(ReadCore(buffer.Span));
        }
        public override void Flush()=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        public override void Write(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
    }

    private sealed class Probe
    {
        public ConcurrentDictionary<Guid,int> Rendered{get;}=new();
        public ConcurrentDictionary<Guid,int> Disposed{get;}=new();
        public TaskCompletionSource<bool> FirstWave{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource<bool> Release{get;}=new(TaskCreationOptions.RunContinuationsAsynchronously);
        public ConcurrentDictionary<Guid,byte> Markers{get;}=new();
    }

    private sealed class Scope(IndependentExportJobRequest request,Probe probe):
        IIndependentExportJobScope,IIndependentExportAccess,IIndependentExportRenderer
    {
        public IIndependentExportAccess Access=>this;
        public IIndependentExportRenderer Renderer=>this;
        public Task RequireCurrent(IndependentExportJobRequest current,IndependentExportAccessOperation operation,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.True(request.MatchesRetry(current));
            return Task.CompletedTask;
        }
        public async Task<Stream> Render(IndependentExportJobRequest current,CancellationToken ct=default)
        {
            Assert.True(request.MatchesRetry(current));
            Assert.Equal(1,probe.Rendered.AddOrUpdate(request.IdempotencyKey,1,(_,n)=>n+1));
            if(probe.Rendered.Count>=3)probe.FirstWave.TrySetResult(true);
            await probe.Release.Task.WaitAsync(ct);
            return new GeneratedStream(probe.Markers[request.IdempotencyKey]);
        }
        public ValueTask DisposeAsync()
        {
            probe.Disposed.AddOrUpdate(request.IdempotencyKey,1,(_,n)=>n+1);
            return ValueTask.CompletedTask;
        }
    }

    private sealed class Factory(Probe probe):IIndependentExportJobScopeFactory
    {
        public Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IIndependentExportJobScope>(new Scope(request,probe));
        }
    }

    [Fact]
    public async Task FourHostedWorkersDrainBoundedMultiOrganizationQueueWithStreamingArtifacts()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptExportLoad_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-export-load-").FullName;
        var hosts=new List<IHost>();
        var probe=new Probe();
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(150));
        var ct=budget.Token;
        try
        {
            builder.InitialCatalog=database;
            await using(var con=new SqlConnection(builder.ConnectionString))
            {
                await con.OpenAsync(ct);
                await con.ExecuteAsync("CREATE TABLE dbo.IndependentReportDesign(GUID uniqueidentifier NOT NULL PRIMARY KEY); CREATE TABLE dbo.IndependentReportLayout(GUID uniqueidentifier NOT NULL PRIMARY KEY);");
                await con.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36E6b-export-job.sql"),ct));
            }
            var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(builder.ConnectionString).Options;
            var settings=new Dictionary<string,string?>
            {
                ["ReportExport:Jobs:Enabled"]="true",["ReportExport:Jobs:Storage:Enabled"]="true",
                ["ReportExport:Jobs:Storage:Root"]=root,["ReportExport:Jobs:Storage:MaxArtifactBytes"]=ArtifactBytes.ToString(),
                ["ReportExport:Jobs:Renderer:Enabled"]="true",["ReportExport:Jobs:Worker:Enabled"]="true",
                ["ReportExport:Jobs:Worker:PollSeconds"]="1",["ReportExport:Jobs:Maintenance:Enabled"]="false",
                ["ReportExport:Jobs:MaxActive"]="12",["ReportExport:Jobs:MaxActivePerOrganization"]="4",
                ["ReportExport:Jobs:MaxRunning"]="3",["ReportExport:Jobs:MaxRunningPerOrganization"]="1",
                ["ReportExport:Jobs:LeaseSeconds"]="60",["ReportExport:Jobs:HeartbeatSeconds"]="2"
            };
            var config=new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
            var policy=IndependentExportQueuePolicy.Load(config);
            var clock=TimeProvider.System;
            async Task<T> Run<T>(Func<IndependentExportJobRepository,Task<T>> action)
            {
                await using var db=new ApplicationDbContext(options,null!);
                return await action(new(db,clock,policy));
            }
            var owners=Enumerable.Range(0,3).Select(_=>new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid())).ToArray();
            IndependentExportJobRequest Request(IndependentExportOwner owner)
                =>IndependentExportJobRequest.Freeze(owner,Guid.NewGuid(),Guid.NewGuid(),new string('a',64),"xlsx",Guid.NewGuid(),null);
            var timer=Stopwatch.StartNew();
            var admitted=new List<IndependentExportJob>();
            for(var wave=0;wave<4;wave++)
            {
                var requests=owners.Select(Request).ToArray();
                foreach(var request in requests)probe.Markers[request.IdempotencyKey]=(byte)(probe.Markers.Count+1);
                // Two competing admissions of each exact request: six clients
                // per wave, only three distinct durable rows.
                var attempts=await Task.WhenAll(requests.SelectMany(request=>Enumerable.Range(0,2)
                    .Select(_=>Run(r=>r.Enqueue(request,ct)))));
                for(var i=0;i<requests.Length;i++)
                {
                    Assert.Equal(attempts[2*i].Id,attempts[2*i+1].Id);
                    admitted.Add(attempts[2*i]);
                }
            }
            Assert.Equal(12,admitted.Select(j=>j.Id).Distinct().Count());
            var admissionMs=timer.Elapsed.TotalMilliseconds;
            foreach(var owner in owners)
                await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Enqueue(Request(owner),ct)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>Run(r=>r.Enqueue(Request(new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid())),ct)));
            var first=admitted[0];
            Assert.Equal(first.Id,(await Run(r=>r.Enqueue(first.Request,ct))).Id);
            // Four independently built hosts share only the SQL database,
            // private storage root, immutable policy and test probe.
            for(var i=0;i<4;i++)
            {
                var hostBuilder=Host.CreateApplicationBuilder(new HostApplicationBuilderSettings{EnvironmentName=Environments.Production});
                hostBuilder.Configuration.AddInMemoryCollection(settings);
                hostBuilder.Services.AddIndependentExportJobRuntime(options);
                hostBuilder.Services.AddScoped<IIndependentExportJobScopeFactory>(_=>new Factory(probe));
                hostBuilder.Services.AddIndependentExportJobHostedProcessing();
                hosts.Add(hostBuilder.Build());
            }
            timer.Restart();
            var memoryBefore=GC.GetTotalMemory(false);
            long sampledHeap=memoryBefore;
            int peakRunning=0;
            // The read-only observer can itself become a SQL deadlock victim
            // while serializable claims and heartbeats are running. Retry only
            // the aborted observation, using a fresh context and the same budget.
            async Task<T> Observe<T>(Func<ApplicationDbContext,Task<T>> read)
            {
                for(var attempt=0;;attempt++)
                {
                    ct.ThrowIfCancellationRequested();
                    try
                    {
                        await using var db=new ApplicationDbContext(options,null!);
                        return await read(db);
                    }
                    catch(SqlException ex) when(ex.Number==1205&&attempt<5)
                    {
                        await Task.Delay(TimeSpan.FromMilliseconds(50*(attempt+1)),ct);
                    }
                }
            }
            async Task<(int Running,int Succeeded)> Snapshot()
            {
                var states=await Observe(db=>db.IndependentExportJob.AsNoTracking()
                    .Select(j=>new{j.Status,j.OrganizationGuid}).ToListAsync(ct));
                var running=states.Where(j=>j.Status=="Running").ToArray();
                Assert.InRange(running.Length,0,3);
                Assert.All(running.GroupBy(j=>j.OrganizationGuid),group=>Assert.Single(group));
                Assert.Equal(12,states.Count);
                Assert.All(states,j=>Assert.Contains(j.Status,new[]{"Queued","Running","Succeeded"}));
                peakRunning=Math.Max(peakRunning,running.Length);
                sampledHeap=Math.Max(sampledHeap,GC.GetTotalMemory(false));
                return (running.Length,states.Count(j=>j.Status=="Succeeded"));
            }
            await Task.WhenAll(hosts.Select(host=>host.StartAsync(ct)));
            await probe.FirstWave.Task.WaitAsync(ct);
            var saturated=await Snapshot();
            Assert.Equal(3,saturated.Running);
            Assert.Equal(0,saturated.Succeeded);
            Assert.Null(await Run(r=>r.Claim(TimeSpan.FromSeconds(60),3,ct)));
            // Hold the first wave through at least one committed heartbeat
            // while every running slot is occupied. No fourth lease may appear.
            while(true)
            {
                var renewed=await Observe(db=>db.IndependentExportJob.CountAsync(j=>j.Status=="Running"&&j.Revision>=3,ct));
                if(renewed==3)break;
                await Task.Delay(100,ct);
            }
            Assert.Equal(3,(await Snapshot()).Running);
            probe.Release.TrySetResult(true);
            while((await Snapshot()).Succeeded<12)
                await Task.Delay(100,ct);
            var drainMs=timer.Elapsed.TotalMilliseconds;
            // Host stop joins the final scope disposal and prevents any more work.
            await Task.WhenAll(hosts.Select(host=>host.StopAsync(ct)));
            Assert.Equal(3,peakRunning);
            Assert.Equal(12,probe.Rendered.Count);Assert.Equal(12,probe.Disposed.Count);
            Assert.All(probe.Rendered.Values,n=>Assert.Equal(1,n));
            Assert.All(probe.Disposed.Values,n=>Assert.Equal(1,n));
            var storage=new IndependentExportArtifactStorage(config,clock);
            var buffer=new byte[65536];
            foreach(var item in admitted)
            {
                var job=await Run(r=>r.Find(item.Request.Owner,item.Id,ct));
                Assert.NotNull(job);
                Assert.Equal(IndependentExportJobStatus.Succeeded,job.Status);
                Assert.Equal(1,job.Attempts);Assert.Null(job.Lease);
                Assert.Equal((long)ArtifactBytes,job.Artifact!.Length);
                var wrong=item.Request.Owner with{User=Guid.NewGuid()};
                Assert.Null(await Run(r=>r.Find(wrong,item.Id,ct)));
                await Assert.ThrowsAsync<ServiceExeption>(()=>storage.Open(job,wrong,ct));
                // Hash verification in Open plus a full content scan against the
                // per-job marker detects any cross-job file corruption or swap.
                await using var stream=await storage.Open(job,item.Request.Owner,ct);
                var marker=probe.Markers[item.Request.IdempotencyKey];long length=0;
                while(true)
                {
                    var n=await stream.ReadAsync(buffer.AsMemory(),ct);
                    if(n==0)break;
                    Assert.Equal(-1,buffer.AsSpan(0,n).IndexOfAnyExcept(marker));
                    length+=n;
                }
                Assert.Equal((long)ArtifactBytes,length);
            }
            Assert.Equal(12,Directory.GetFiles(root,"*.artifact",SearchOption.AllDirectories).Length);
            Assert.Empty(Directory.GetFiles(root,".stage-*",SearchOption.AllDirectories));
            Assert.Null(await Run(r=>r.Claim(TimeSpan.FromSeconds(60),3,ct)));
            output.WriteLine($"Queue load: 24 admission attempts, 12 unique jobs, 4 hosts, peak SQL running={peakRunning}, output={12L*ArtifactBytes} bytes.");
            output.WriteLine($"Admission={admissionMs:F0} ms, drain including heartbeat gate={drainMs:F0} ms; managed heap sampled baseline={memoryBefore}, max={sampledHeap} bytes (diagnostic, not isolated RSS).");
        }
        finally
        {
            probe.Release.TrySetResult(true);
            try
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(20));
                await Task.WhenAll(hosts.Select(host=>host.StopAsync(stop.Token)));
            }
            finally
            {
                foreach(var host in hosts)host.Dispose();
                Directory.Delete(root,true);
                SqlConnection.ClearAllPools();
                await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
            }
        }
    }
}
