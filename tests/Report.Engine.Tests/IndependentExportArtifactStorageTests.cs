using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentExportArtifactStorageTests
{
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private sealed class Clock:TimeProvider
    {
        public DateTimeOffset Value=Now;
        public override DateTimeOffset GetUtcNow()=>Value;
    }
    private static IndependentExportJob Job()
        =>IndependentExportJob.Enqueue(IndependentExportJobRequest.Freeze(
            new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid()),Guid.NewGuid(),Guid.NewGuid(),
            new string('a',64),"pdf",Guid.NewGuid(),null),Now).Claim(Now,TimeSpan.FromSeconds(30),2);
    private static IndependentExportArtifactStorage Storage(string root,Clock clock,long max=1000000,bool enabled=true)
        =>new(new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Storage:Enabled"]=enabled.ToString(),
            ["ReportExport:Jobs:Storage:Root"]=root,
            ["ReportExport:Jobs:Storage:MaxArtifactBytes"]=max.ToString()
        }).Build(),clock);
    private static string Root()=>Directory.CreateTempSubdirectory("report-export-").FullName;

    [Fact]
    public async Task PrivateCandidateIsReadableOnlyFromSucceededScopedJobAndExactBytes()
    {
        var root=Root();
        try
        {
            var clock=new Clock();var job=Job();var store=Storage(root,clock);
            var bytes=Encoding.UTF8.GetBytes("sample PDF candidate");
            using var source=new MemoryStream(bytes);
            var artifact=await store.Stage(job,job.Lease!.Value,source);
            Assert.Equal(bytes.LongLength,artifact.Length);
            Assert.Equal(Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(),artifact.Sha256);
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Open(job,job.Request.Owner));
            var completed=job.Complete(job.Lease.Value,Now,artifact);
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Open(completed,job.Request.Owner with{User=Guid.NewGuid()}));
            var reopened=Storage(root,clock);
            await using(var stream=await reopened.Open(completed,job.Request.Owner))
            {
                using var copy=new MemoryStream();
                await stream.CopyToAsync(copy);
                Assert.Equal(bytes,copy.ToArray());
            }
            using var retry=new MemoryStream(bytes);
            Assert.Equal(artifact,await store.Stage(job,job.Lease.Value,retry));
            var folder=Path.Combine(root,job.Request.Owner.Organization.ToString("N"),job.Id.ToString("N"));
            Assert.Single(Directory.GetFiles(folder));
            var expired=completed.Expire(Now.AddHours(2),TimeSpan.FromHours(1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Open(expired,job.Request.Owner));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task RejectsInvalidLeaseDisabledStorageAndOverBudgetWithoutLeavingPartialFiles()
    {
        var root=Root();
        try
        {
            var clock=new Clock();var job=Job();var store=Storage(root,clock,8);
            using var source=new MemoryStream(new byte[9]);
            await Assert.ThrowsAsync<ServiceExeption>(()=>Storage(root,clock,enabled:false).Stage(job,job.Lease!.Value,source));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Stage(job,Guid.NewGuid(),source));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Stage(job,job.Lease!.Value,source));
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
            using var empty=new MemoryStream();
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Stage(job,job.Lease!.Value,empty));
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
            clock.Value=Now.AddSeconds(30);
            using var valid=new MemoryStream(new byte[4]);
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Stage(job,job.Lease!.Value,valid));
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task DistinctAttemptsNeverReplaceAnotherCandidate()
    {
        var root=Root();
        try
        {
            var clock=new Clock();var first=Job();var store=Storage(root,clock);
            using var a=new MemoryStream(new byte[]{1,2,3});
            var old=await store.Stage(first,first.Lease!.Value,a);
            clock.Value=Now.AddSeconds(30);
            var second=first.Recover(clock.Value,2).Claim(clock.Value,TimeSpan.FromSeconds(30),2);
            using var b=new MemoryStream(new byte[]{4,5,6});
            var latest=await store.Stage(second,second.Lease!.Value,b);
            Assert.NotEqual(old.Sha256,latest.Sha256);
            var done=second.Complete(second.Lease.Value,clock.Value,latest);
            await using var stream=await store.Open(done,done.Request.Owner);
            Assert.Equal(4,stream.ReadByte());
            Assert.Equal(2,Directory.GetFiles(root,"*.artifact",SearchOption.AllDirectories).Length);
        }
        finally{Directory.Delete(root,true);}
    }

    private sealed class CancellingSource(CancellationTokenSource cancellation):MemoryStream(new byte[100000])
    {
        public override ValueTask<int> ReadAsync(Memory<byte> buffer,CancellationToken cancellationToken=default)
        {
            var read=base.Read(buffer.Span);
            cancellation.Cancel();
            return ValueTask.FromResult(read);
        }
    }

    [Fact]
    public async Task CancellationCleansOnlyOwnedPartialStage()
    {
        var root=Root();
        try
        {
            var job=Job();var store=Storage(root,new Clock());
            using var cancellation=new CancellationTokenSource();
            using var source=new CancellingSource(cancellation);
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.Stage(job,job.Lease!.Value,source,cancellation.Token));
            Assert.Empty(Directory.GetFiles(root,"*",SearchOption.AllDirectories));
        }
        finally{Directory.Delete(root,true);}
    }
}
