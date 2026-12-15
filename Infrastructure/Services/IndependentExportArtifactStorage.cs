using System.Security.Cryptography;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal local-filesystem candidate store. The caller must independently
// authorize the report and commit the job's completion CAS before serving bytes.
// Provision a dedicated, private, quota-managed filesystem outside web roots.
public sealed class IndependentExportArtifactStorage(IConfiguration configuration,TimeProvider clock)
{
    private static ServiceExeption Denied()=>new("فایل خروجی گزارش معتبر نیست یا در دسترس نیست.");
    private static bool Hash(string? value)=>value?.Length==64&&value.All(c=>c is >= '0' and <= '9' or >= 'a' and <= 'f');
    private long MaxBytes()
    {
        var max=configuration.GetValue("ReportExport:Jobs:Storage:MaxArtifactBytes",2_000_000_000L);
        if(max<1||max>1_000_000_000_000L)throw Denied();
        return max;
    }
    private string Root()
    {
        if(!configuration.GetValue<bool>("ReportExport:Jobs:Storage:Enabled"))throw Denied();
        var configured=configuration["ReportExport:Jobs:Storage:Root"];
        if(string.IsNullOrWhiteSpace(configured)||!Path.IsPathFullyQualified(configured))throw Denied();
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(configured));
        if(root==Path.GetPathRoot(root))throw Denied();
        // Require an operator-provisioned existing root and reject linked ancestors.
        for(DirectoryInfo? part=new(root);part!=null;part=part.Parent)
            CheckDirectory(part.FullName);
        return root;
    }
    private static void CheckDirectory(string path)
    {
        var attributes=File.GetAttributes(path);
        if((attributes&FileAttributes.Directory)==0||(attributes&FileAttributes.ReparsePoint)!=0)throw Denied();
    }
    private static string Child(string parent,string name,bool create)
    {
        var path=Path.Combine(parent,name);
        if(create&&!Directory.Exists(path))Directory.CreateDirectory(path);
        CheckDirectory(path);
        return path;
    }
    private string Folder(IndependentExportJob job,bool create,string? root=null)
    {
        if(job==null||job.Id==Guid.Empty||job.Request.Owner.Organization==Guid.Empty)throw Denied();
        return Child(Child(root??Root(),job.Request.Owner.Organization.ToString("N"),create),job.Id.ToString("N"),create);
    }
    private static string ArtifactPath(string folder,IndependentExportArtifact artifact)
    {
        if(artifact==null||artifact.Length<=0||!Hash(artifact.Sha256))throw Denied();
        return Path.Combine(folder,artifact.Sha256+".artifact");
    }
    private void CheckLease(IndependentExportJob job,Guid lease)
    {
        var now=clock.GetUtcNow();
        if(job.Status!=IndependentExportJobStatus.Running||lease==Guid.Empty||job.Lease!=lease||
            job.LeaseUntil==null||now<job.Updated||now>=job.LeaseUntil.Value)throw Denied();
    }

    // Copy with bounded memory. A successful return is only a private candidate,
    // not a published download. Never remove an existing content-addressed file
    // on a lost CAS: another attempt may legitimately refer to the same bytes.
    public Task<IndependentExportArtifact> Stage(IndependentExportJob job,Guid lease,Stream source,
        CancellationToken ct=default)
        =>StageCore(job,lease,source,()=>job,ct);

    // Only the owning worker may supply snapshots of its successfully committed
    // heartbeat renewals. Storage never performs concurrent metadata queries.
    internal Task<IndependentExportArtifact> StageRenewable(IndependentExportJob job,Stream source,
        Func<IndependentExportJob> current,CancellationToken ct)
        =>StageCore(job,job.Lease??Guid.Empty,source,current,ct);

    private async Task<IndependentExportArtifact> StageCore(IndependentExportJob job,Guid lease,Stream source,
        Func<IndependentExportJob> current,CancellationToken ct)
    {
        void RequireLease()
        {
            ct.ThrowIfCancellationRequested();
            var latest=current();
            if(latest.Id!=job.Id||latest.Request.Owner!=job.Request.Owner||
                latest.Request.Fingerprint!=job.Request.Fingerprint||latest.Revision<job.Revision)
                throw Denied();
            CheckLease(latest,lease);
        }
        RequireLease();
        if(source==null||!source.CanRead)throw Denied();
        var max=MaxBytes();
        var folder=Folder(job,true);
        var stage=Path.Combine(folder,".stage-"+lease.ToString("N")+"-"+Guid.NewGuid().ToString("N"));
        var created=false;
        try
        {
            long length=0;
            string digest;
            using(var hash=IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                await using var target=new FileStream(stage,FileMode.CreateNew,FileAccess.Write,FileShare.None,
                    65536,FileOptions.Asynchronous|FileOptions.SequentialScan);
                created=true;
                var buffer=new byte[65536];
                while(true)
                {
                    RequireLease();
                    var read=await source.ReadAsync(buffer.AsMemory(),ct);
                    RequireLease();
                    if(read==0)break;
                    if(read>max-length)throw Denied();
                    await target.WriteAsync(buffer.AsMemory(0,read),ct);
                    hash.AppendData(buffer,0,read);length+=read;
                }
                if(length==0)throw Denied();
                await target.FlushAsync(ct);
                target.Flush(true);
                digest=Convert.ToHexString(hash.GetHashAndReset()).ToLowerInvariant();
            }
            RequireLease();
            var artifact=new IndependentExportArtifact(length,digest);
            var final=ArtifactPath(folder,artifact);
            try{File.Move(stage,final,overwrite:false);created=false;}
            catch(IOException) when(File.Exists(final))
            {
                // A concurrent identical candidate may already exist. Verify
                // the exact bytes instead of replacing or trusting that file.
                await using var verified=await OpenVerified(final,artifact,ct);
            }
            RequireLease();
            return artifact;
        }
        finally
        {
            if(created)File.Delete(stage);
        }
    }

    private static async Task<FileStream> OpenVerified(string path,IndependentExportArtifact artifact,CancellationToken ct)
    {
        var attributes=File.GetAttributes(path);
        if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)throw Denied();
        var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read,65536,
            FileOptions.Asynchronous|FileOptions.SequentialScan);
        try
        {
            if(stream.Length!=artifact.Length)throw Denied();
            var digest=Convert.ToHexString(await SHA256.HashDataAsync(stream,ct)).ToLowerInvariant();
            if(digest!=artifact.Sha256||stream.Length!=artifact.Length)throw Denied();
            stream.Position=0;
            return stream;
        }
        catch{await stream.DisposeAsync();throw;}
    }

    // Do not clean active or merely terminal jobs. The caller must reload the
    // durable expiry tombstone before invoking this internal operation.
    // Unknown entries and linked paths are preserved, never recursively deleted.
    internal IndependentExportCleanupResult CleanupExpired(IndependentExportJob job,int batchSize,
        CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(job.Status!=IndependentExportJobStatus.Expired||job.Artifact!=null||batchSize<1||batchSize>1024)
            throw Denied();
        // Missing or misconfigured storage root is not successful cleanup.
        var root=Root();
        string folder;
        try{folder=Folder(job,false,root);}
        catch(FileNotFoundException){return new(0,0,false);}
        catch(DirectoryNotFoundException){return new(0,0,false);}
        int removed=0,deferred=0,examined=0;
        foreach(var path in Directory.EnumerateFileSystemEntries(folder))
        {
            ct.ThrowIfCancellationRequested();
            if(examined++>=batchSize)return new(removed,deferred,true);
            if(!KnownFileName(Path.GetFileName(path))){deferred++;continue;}
            try
            {
                var attributes=File.GetAttributes(path);
                if((attributes&(FileAttributes.Directory|FileAttributes.ReparsePoint))!=0)
                {deferred++;continue;}
                // Respect cooperative readers/writers; on Windows deletion of an
                // open file also fails unless the handle permits deletion.
                using(var probe=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.None)){}
                File.Delete(path);
                removed++;
            }
            catch(FileNotFoundException){}
            catch(DirectoryNotFoundException){}
            catch(IOException){deferred++;}
            catch(UnauthorizedAccessException){deferred++;}
        }
        // Keep the folder and metadata tombstone. A delayed stale worker may
        // leave another private candidate; a later pass can remove it.
        return new(removed,deferred,false);
    }

    private static bool KnownFileName(string name)
    {
        if(name.EndsWith(".artifact",StringComparison.Ordinal))return Hash(name[..^9]);
        if(!name.StartsWith(".stage-",StringComparison.Ordinal)||name.Length!=72||name[39]!='-')return false;
        return Guid.TryParseExact(name[7..39],"N",out var lease)&&lease!=Guid.Empty&&
            name[7..39]==lease.ToString("N")&&Guid.TryParseExact(name[40..],"N",out var nonce)&&
            nonce!=Guid.Empty&&name[40..]==nonce.ToString("N");
    }

    // Only a freshly loaded, durably succeeded job may be supplied by the
    // authorized orchestration. This method does not query Identity or the DB.
    // The returned stream belongs to the caller.
    public async Task<Stream> Open(IndependentExportJob job,IndependentExportOwner owner,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        job.Request.RequireOwner(owner);
        if(job.Status!=IndependentExportJobStatus.Succeeded||job.Artifact==null)throw Denied();
        return await OpenVerified(ArtifactPath(Folder(job,false),job.Artifact),job.Artifact,ct);
    }
}
