using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Internal contract only. All scope and definition stamps must originate from
// current server authorization, never from a client-supplied identity.
public sealed record IndependentExportOwner(Guid User,Guid Role,Guid Organization);

public sealed class IndependentExportJobRequest
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    public IndependentExportOwner Owner {get;}
    public Guid ReportGuid {get;}
    public Guid? RevisionGuid {get;}
    public string DefinitionStamp {get;}
    public string Format {get;}
    public Guid IdempotencyKey {get;}
    public string InputsJson {get;}
    public string Fingerprint {get;}

    private IndependentExportJobRequest(IndependentExportOwner owner,Guid report,Guid? revision,
        string stamp,string format,Guid key,string inputs)
    {
        Owner=owner;ReportGuid=report;RevisionGuid=revision;DefinitionStamp=stamp;
        Format=format;IdempotencyKey=key;InputsJson=inputs;
        Fingerprint=Convert.ToHexString(SHA256.HashData(JsonSerializer.SerializeToUtf8Bytes(
            new{owner,report,revision,stamp,format,inputs},Json))).ToLowerInvariant();
    }

    internal static ServiceExeption Denied()=>new("درخواست خروجی گزارش معتبر نیست یا در دسترس نیست.");
    internal static bool IsHash(string? value)=>value?.Length==64&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');

    public static IndependentExportJobRequest Freeze(IndependentExportOwner owner,Guid report,Guid? revision,
        string definitionStamp,string format,Guid idempotencyKey,IReadOnlyList<ReportParameterInput>? supplied)
    {
        if(owner==null||owner.User==Guid.Empty||owner.Role==Guid.Empty||owner.Organization==Guid.Empty||
            report==Guid.Empty||revision==Guid.Empty||idempotencyKey==Guid.Empty||
            !IsHash(definitionStamp)||format is not ("csv" or "xlsx" or "pdf"))throw Denied();
        return new(owner,report,revision,definitionStamp,format,idempotencyKey,EncodeInputs(supplied));
    }

    // Snapshot untrusted inputs before any asynchronous metadata reads.
    public static IReadOnlyList<ReportParameterInput> SnapshotInputs(IReadOnlyList<ReportParameterInput>? supplied)
        =>JsonSerializer.Deserialize<ReportParameterInput[]>(EncodeInputs(supplied),Json)??throw Denied();

    private static string EncodeInputs(IReadOnlyList<ReportParameterInput>? supplied)
    {
        if(supplied?.Count>100)throw Denied();
        var ids=new HashSet<Guid>();
        var inputs=new List<ReportParameterInput>();
        foreach(var input in supplied??Array.Empty<ReportParameterInput>())
        {
            if(input==null||input.ParameterId==Guid.Empty||!ids.Add(input.ParameterId)||input.Value==null||
                input.Value.Values==null||input.Value.Values.Count>100||
                input.Value.Mode is not ("value" or "null" or "skip")||
                (input.Value.Mode=="value"?input.Value.Values.Count==0:input.Value.Values.Count!=0)||
                input.Value.Values.Any(v=>v==null||v.Length>4000))throw Denied();
            inputs.Add(new(input.ParameterId,new(input.Value.Mode,input.Value.Values.ToArray())));
        }
        // Canonicalize only parameter IDs; never reorder a range or multi-value payload.
        var json=JsonSerializer.Serialize(inputs.OrderBy(i=>i.ParameterId).ToArray(),Json);
        if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
        return json;
    }

    // Structural capture is not typed binding or permission validation.
    // The future executor must rebind the frozen logical inputs against the pinned report.
    public IReadOnlyList<ReportParameterInput> ReadInputs()
        =>JsonSerializer.Deserialize<ReportParameterInput[]>(InputsJson,Json)??throw Denied();

    public void RequireOwner(IndependentExportOwner current)
    {
        if(current!=Owner)throw Denied();
    }

    public bool MatchesRetry(IndependentExportJobRequest other)
        =>other!=null&&Owner==other.Owner&&IdempotencyKey==other.IdempotencyKey&&Fingerprint==other.Fingerprint;
}

public enum IndependentExportJobStatus {Queued,Running,Succeeded,Failed,Cancelled,Expired}
public sealed record IndependentExportArtifact(long Length,string Sha256);

// Pure immutable transition model. Persistence must apply each transition with
// compare-and-swap on Revision and enforce a unique owner/idempotency key.
public sealed record IndependentExportJob
{
    public Guid Id {get;private init;}
    public IndependentExportJobRequest Request {get;private init;}=null!;
    public IndependentExportJobStatus Status {get;private init;}
    public long Revision {get;private init;}
    public int Attempts {get;private init;}
    public Guid? Lease {get;private init;}
    public DateTimeOffset? LeaseUntil {get;private init;}
    public DateTimeOffset Created {get;private init;}
    public DateTimeOffset Updated {get;private init;}
    public IndependentExportArtifact? Artifact {get;private init;}

    private IndependentExportJob(){}
    private static ServiceExeption Denied()=>IndependentExportJobRequest.Denied();

    public static IndependentExportJob Enqueue(IndependentExportJobRequest request,DateTimeOffset now)
    {
        if(request==null)throw Denied();
        return new(){Id=Guid.NewGuid(),Request=request,Status=IndependentExportJobStatus.Queued,
            Revision=1,Created=now,Updated=now};
    }

    // Rehydrate only a trusted persistence record after verifying its request fingerprint.
    public static IndependentExportJob Restore(Guid id,IndependentExportJobRequest request,IndependentExportJobStatus status,
        long revision,int attempts,Guid? lease,DateTimeOffset? leaseUntil,DateTimeOffset created,DateTimeOffset updated,
        IndependentExportArtifact? artifact)
    {
        if(id==Guid.Empty||request==null||!Enum.IsDefined(status)||revision<1||attempts is <0 or >10||
            updated<created||revision<=attempts)throw Denied();
        if(status==IndependentExportJobStatus.Running)
        {
            if(lease==null||lease==Guid.Empty||leaseUntil==null||leaseUntil<=updated||attempts<1)throw Denied();
        }
        else if(lease!=null||leaseUntil!=null)throw Denied();
        if(status==IndependentExportJobStatus.Succeeded)
        {
            if(attempts<1||artifact==null||artifact.Length<=0||!IndependentExportJobRequest.IsHash(artifact.Sha256))throw Denied();
        }
        else if(artifact!=null)throw Denied();
        if(revision==1&&(status!=IndependentExportJobStatus.Queued||attempts!=0||updated!=created))throw Denied();
        if(status==IndependentExportJobStatus.Failed&&attempts<1)throw Denied();
        return new(){Id=id,Request=request,Status=status,Revision=revision,Attempts=attempts,Lease=lease,
            LeaseUntil=leaseUntil,Created=created,Updated=updated,Artifact=artifact};
    }

    private void CheckTime(DateTimeOffset now)
    {
        if(now<Updated||Revision==long.MaxValue)throw Denied();
    }
    private void CheckLease(Guid lease,DateTimeOffset now)
    {
        CheckTime(now);
        if(Status!=IndependentExportJobStatus.Running||lease==Guid.Empty||Lease!=lease||
            LeaseUntil==null||now>=LeaseUntil.Value)throw Denied();
    }
    private static void CheckPolicy(TimeSpan duration,int maxAttempts)
    {
        if(duration<TimeSpan.FromSeconds(1)||duration>TimeSpan.FromMinutes(30)||maxAttempts is <1 or >10)throw Denied();
    }
    public IndependentExportJob Claim(DateTimeOffset now,TimeSpan duration,int maxAttempts)
    {
        CheckTime(now);CheckPolicy(duration,maxAttempts);
        if(Status!=IndependentExportJobStatus.Queued||Attempts>=maxAttempts)throw Denied();
        return this with{Status=IndependentExportJobStatus.Running,Attempts=Attempts+1,Lease=Guid.NewGuid(),
            LeaseUntil=now+duration,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Renew(Guid lease,DateTimeOffset now,TimeSpan duration)
    {
        CheckLease(lease,now);CheckPolicy(duration,1);
        var until=now+duration;
        if(until<=LeaseUntil!.Value)throw Denied();
        return this with{LeaseUntil=until,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Recover(DateTimeOffset now,int maxAttempts)
    {
        CheckTime(now);CheckPolicy(TimeSpan.FromSeconds(1),maxAttempts);
        if(Status!=IndependentExportJobStatus.Running||LeaseUntil==null||now<LeaseUntil.Value)throw Denied();
        return this with{Status=Attempts<maxAttempts?IndependentExportJobStatus.Queued:IndependentExportJobStatus.Failed,
            Lease=null,LeaseUntil=null,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Complete(Guid lease,DateTimeOffset now,IndependentExportArtifact artifact)
    {
        CheckLease(lease,now);
        if(artifact==null||artifact.Length<=0||!IndependentExportJobRequest.IsHash(artifact.Sha256))throw Denied();
        return this with{Status=IndependentExportJobStatus.Succeeded,Artifact=artifact,Lease=null,
            LeaseUntil=null,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Fail(Guid lease,DateTimeOffset now)
    {
        CheckLease(lease,now);
        return this with{Status=IndependentExportJobStatus.Failed,Lease=null,LeaseUntil=null,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Cancel(IndependentExportOwner owner,DateTimeOffset now)
    {
        Request.RequireOwner(owner);CheckTime(now);
        if(Status==IndependentExportJobStatus.Cancelled)return this;
        if(Status is not (IndependentExportJobStatus.Queued or IndependentExportJobStatus.Running))throw Denied();
        return this with{Status=IndependentExportJobStatus.Cancelled,Lease=null,LeaseUntil=null,Revision=Revision+1,Updated=now};
    }
    public IndependentExportJob Expire(DateTimeOffset now,TimeSpan retention)
    {
        CheckTime(now);
        if(retention<=TimeSpan.Zero||Status is not (IndependentExportJobStatus.Succeeded or IndependentExportJobStatus.Failed or IndependentExportJobStatus.Cancelled)||
            now-Updated<retention)throw Denied();
        return this with{Status=IndependentExportJobStatus.Expired,Artifact=null,Revision=Revision+1,Updated=now};
    }
}
