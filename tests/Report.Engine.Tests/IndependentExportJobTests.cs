using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentExportJobTests
{
    private static readonly DateTimeOffset Now=new(2026,1,1,0,0,0,TimeSpan.Zero);
    private static readonly TimeSpan LeaseDuration=TimeSpan.FromSeconds(30);
    private static IndependentExportOwner Owner()=>new(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
    private static IndependentExportJobRequest Request()=>IndependentExportJobRequest.Freeze(
        Owner(),Guid.NewGuid(),Guid.NewGuid(),new string('a',64),"pdf",Guid.NewGuid(),null);
    private static IndependentExportArtifact Artifact()=>new(1024,new string('b',64));

    [Fact]
    public void FreezesInputsAndMatchesOnlyExactScopedIdempotentRetries()
    {
        var owner=Owner();var report=Guid.NewGuid();var revision=Guid.NewGuid();var key=Guid.NewGuid();
        var values=new List<string>{"1","2"};
        var first=new ReportParameterInput(Guid.NewGuid(),new("value",values));
        var second=new ReportParameterInput(Guid.NewGuid(),new("skip",Array.Empty<string>()));
        IndependentExportJobRequest Freeze(IndependentExportOwner scope,string format,IReadOnlyList<ReportParameterInput>? inputs)
            =>IndependentExportJobRequest.Freeze(scope,report,revision,new string('a',64),format,key,inputs);
        var request=Freeze(owner,"xlsx",new[]{first,second});
        Assert.True(request.MatchesRetry(Freeze(owner,"xlsx",new[]{second,first})));
        Assert.False(request.MatchesRetry(Freeze(owner,"csv",new[]{first,second})));
        Assert.False(request.MatchesRetry(Freeze(owner with{User=Guid.NewGuid()},"xlsx",new[]{first,second})));
        var snapshot=IndependentExportJobRequest.SnapshotInputs(new[]{first,second});
        Assert.Throws<ServiceExeption>(()=>IndependentExportJobRequest.SnapshotInputs(new[]{first,first}));
        values[0]="changed";
        Assert.Equal(new[]{"1","2"},snapshot.Single(i=>i.ParameterId==first.ParameterId).Value.Values);
        Assert.True(request.MatchesRetry(Freeze(owner,"xlsx",snapshot)));
        Assert.Equal(new[]{"1","2"},request.ReadInputs().Single(i=>i.ParameterId==first.ParameterId).Value.Values);
        Assert.False(request.MatchesRetry(Freeze(owner,"xlsx",new[]{first,second})));
        Assert.Throws<ServiceExeption>(()=>Freeze(owner,"xlsx",new[]{first,first}));
        Assert.Throws<ServiceExeption>(()=>Freeze(owner with{Organization=Guid.Empty},"xlsx",null));
        Assert.Throws<ServiceExeption>(()=>request.RequireOwner(owner with{Role=Guid.NewGuid()}));
    }

    [Fact]
    public void LeaseFencesExpiredAndReclaimedWorkers()
    {
        var queued=IndependentExportJob.Enqueue(Request(),Now);
        var running=queued.Claim(Now,LeaseDuration,2);
        Assert.Equal(1,running.Attempts);
        Assert.Equal(queued.Revision+1,running.Revision);
        var lease=running.Lease!.Value;
        Assert.Throws<ServiceExeption>(()=>running.Complete(Guid.NewGuid(),Now,Artifact()));
        Assert.Throws<ServiceExeption>(()=>running.Recover(Now,2));
        var renewed=running.Renew(lease,Now.AddSeconds(15),LeaseDuration);
        Assert.Equal(Now.AddSeconds(45),renewed.LeaseUntil);
        Assert.Throws<ServiceExeption>(()=>renewed.Complete(lease,Now.AddSeconds(45),Artifact()));
        var recovered=renewed.Recover(Now.AddSeconds(45),2);
        Assert.Equal(IndependentExportJobStatus.Queued,recovered.Status);
        Assert.Null(recovered.Lease);
        var reclaimed=recovered.Claim(Now.AddSeconds(46),LeaseDuration,2);
        Assert.NotEqual(lease,reclaimed.Lease);
        Assert.Throws<ServiceExeption>(()=>reclaimed.Complete(lease,Now.AddSeconds(47),Artifact()));
        var failed=reclaimed.Recover(Now.AddSeconds(76),2);
        Assert.Equal(IndependentExportJobStatus.Failed,failed.Status);
        Assert.Null(failed.Artifact);
        Assert.Throws<ServiceExeption>(()=>failed.Claim(Now.AddSeconds(77),LeaseDuration,2));
    }

    [Fact]
    public void CancelAndExpireDoNotExposeArtifactsAndRequireOwner()
    {
        var job=IndependentExportJob.Enqueue(Request(),Now).Claim(Now,LeaseDuration,2);
        var owner=job.Request.Owner;
        Assert.Throws<ServiceExeption>(()=>job.Cancel(owner with{Organization=Guid.NewGuid()},Now));
        var cancelled=job.Cancel(owner,Now.AddSeconds(1));
        Assert.Equal(cancelled,cancelled.Cancel(owner,Now.AddSeconds(2)));
        Assert.Throws<ServiceExeption>(()=>cancelled.Complete(job.Lease!.Value,Now.AddSeconds(2),Artifact()));
        Assert.Throws<ServiceExeption>(()=>cancelled.Claim(Now.AddSeconds(2),LeaseDuration,2));
        var done=job.Complete(job.Lease!.Value,Now.AddSeconds(2),Artifact());
        Assert.Equal(IndependentExportJobStatus.Succeeded,done.Status);
        Assert.Equal(Artifact(),done.Artifact);
        Assert.Null(done.Lease);
        Assert.Throws<ServiceExeption>(()=>done.Cancel(owner,Now.AddSeconds(3)));
        Assert.Throws<ServiceExeption>(()=>done.Expire(Now.AddSeconds(3),TimeSpan.FromHours(1)));
        var expired=done.Expire(Now.AddHours(2),TimeSpan.FromHours(1));
        Assert.Equal(IndependentExportJobStatus.Expired,expired.Status);
        Assert.Null(expired.Artifact);
    }

    [Fact]
    public void RejectsInvalidLeasePolicyClockAndArtifact()
    {
        var job=IndependentExportJob.Enqueue(Request(),Now);
        Assert.Throws<ServiceExeption>(()=>job.Claim(Now.AddSeconds(-1),LeaseDuration,2));
        Assert.Throws<ServiceExeption>(()=>job.Claim(Now,TimeSpan.Zero,2));
        Assert.Throws<ServiceExeption>(()=>job.Claim(Now,LeaseDuration,0));
        var running=job.Claim(Now,LeaseDuration,2);
        Assert.Throws<ServiceExeption>(()=>running.Complete(running.Lease!.Value,Now,new(0,new string('a',64))));
        Assert.Throws<ServiceExeption>(()=>running.Complete(running.Lease!.Value,Now,new(1,"invalid")));
        Assert.Equal(IndependentExportJobStatus.Failed,running.Fail(running.Lease!.Value,Now).Status);
    }
}
