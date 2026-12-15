using System.Text.Json;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Internal filesystem repository, not a public upload API or an authorization
// provider. Require a dedicated private directory under the service identity.
public sealed class PrivateCustomPrintFontStorage : ICustomPrintFontStorage
{
    private readonly IConfiguration configuration;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);

    public PrivateCustomPrintFontStorage(IConfiguration configuration)=>this.configuration=configuration;

    private string Root()
    {
        if(!configuration.GetValue<bool>("ReportExport:Fonts:Storage:Enabled"))throw CustomPrintFontContract.Denied();
        var value=configuration["ReportExport:Fonts:Storage:Root"];
        if(string.IsNullOrWhiteSpace(value)||!Path.IsPathFullyQualified(value))throw CustomPrintFontContract.Denied();
        var root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(value));
        if(root==Path.GetPathRoot(root))throw CustomPrintFontContract.Denied();
        return root;
    }

    private static string DirectoryPath(string path,bool create)
    {
        if(create)Directory.CreateDirectory(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0||!Directory.Exists(path))
            throw CustomPrintFontContract.Denied();
        return path;
    }

    private string Family(Guid organization,PrintFontReference reference,bool create)
    {
        if(organization==Guid.Empty)throw CustomPrintFontContract.Denied();
        CustomPrintFontContract.CheckReference(reference);
        var root=DirectoryPath(Root(),create);
        var org=DirectoryPath(Path.Combine(root,organization.ToString("N")),create);
        return DirectoryPath(Path.Combine(org,reference.FamilyId),create);
    }

    private const string PublicationLock=".publication.lock";

    // A cooperative exclusive file handle serializes publishers sharing a private
    // local filesystem, including separate service processes. Never unlink the lock.
    // The operator must enforce service-identity ACLs and a filesystem disk quota.
    private static FileStream LockOrganization(string organization)
    {
        var path=Path.Combine(organization,PublicationLock);
        var budget=System.Diagnostics.Stopwatch.StartNew();
        while(true)
        {
            if(File.Exists(path)&&(File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
                throw CustomPrintFontContract.Denied();
            try{return new FileStream(path,FileMode.OpenOrCreate,FileAccess.ReadWrite,FileShare.None);}
            catch(IOException) when(budget.Elapsed<TimeSpan.FromSeconds(5))
            {Thread.Sleep(25);}
        }
    }

    private void CheckPublicationBudget(string organization,bool newFamily,long incomingBytes)
    {
        var section=configuration.GetSection("ReportExport:Fonts:Storage");
        var maxFamilies=section.GetValue("MaxFamiliesPerOrganization",64);
        var maxVersions=section.GetValue("MaxVersionsPerOrganization",128);
        var maxBytes=section.GetValue("MaxBytesPerOrganization",512_000_000L);
        if(maxFamilies is <1 or >1024||maxVersions is <1 or >4096||
            maxBytes is <1 or >16_000_000_000L||incomingBytes<1||incomingBytes>maxBytes)
            throw CustomPrintFontContract.Denied();

        var families=newFamily?1:0;
        var versions=1;
        var bytes=incomingBytes;
        void RequireBudget()
        {
            if(families>maxFamilies||versions>maxVersions||bytes>maxBytes)
                throw CustomPrintFontContract.Denied();
        }
        foreach(var family in Directory.EnumerateFileSystemEntries(organization))
        {
            var name=Path.GetFileName(family);
            if(name==PublicationLock)continue;
            if(!name.StartsWith("custom-",StringComparison.Ordinal)||
                !Guid.TryParseExact(name[7..],"N",out var id)||CustomPrintFontContract.FamilyId(id)!=name)
                throw CustomPrintFontContract.Denied();
            _=DirectoryPath(family,false);
            families++;RequireBudget();
            foreach(var version in Directory.EnumerateFileSystemEntries(family))
            {
                // Unexpected files and abandoned stages fail closed. No automatic
                // deletion of a version or interrupted upload is performed.
                CustomPrintFontContract.CheckReference(new(name,Path.GetFileName(version)));
                _=DirectoryPath(version,false);
                versions++;RequireBudget();
                var regular=false;var descriptor=false;var bold=false;
                foreach(var file in Directory.EnumerateFileSystemEntries(version))
                {
                    if((File.GetAttributes(file)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0)
                        throw CustomPrintFontContract.Denied();
                    var length=new FileInfo(file).Length;
                    switch(Path.GetFileName(file))
                    {
                        case "regular.sfnt" when !regular&&length is >0 and <=CustomPrintFontContract.MaxFaceBytes:
                            regular=true;break;
                        case "bold.sfnt" when !bold&&length is >0 and <=CustomPrintFontContract.MaxFaceBytes:
                            bold=true;break;
                        case "descriptor.json" when !descriptor&&length is >0 and <=32_768:
                            descriptor=true;break;
                        default:throw CustomPrintFontContract.Denied();
                    }
                    bytes+=length;RequireBudget();
                }
                if(!regular||!descriptor)throw CustomPrintFontContract.Denied();
            }
        }
        RequireBudget();
    }

    public CustomPrintFontDescriptor Retain(Guid organization,Guid role,Guid family,string displayName,
        string licenseDeclaration,SanitizedPrintFont regular,SanitizedPrintFont? bold)
    {
        try
        {
            _=Root();
            var asset=CustomPrintFontContract.Create(organization,role,family,displayName,licenseDeclaration,regular,bold);
            var reference=asset.Descriptor.Reference;
            var root=DirectoryPath(Root(),true);
            var org=DirectoryPath(Path.Combine(root,organization.ToString("N")),true);
            using var publication=LockOrganization(org);
            var parent=Path.Combine(org,reference.FamilyId);
            var newFamily=!Directory.Exists(parent);
            if(!newFamily)_=DirectoryPath(parent,false);
            var final=Path.Combine(parent,reference.VersionId);
            // An exact retry is read-only and does not consume quota again.
            if(!newFamily&&Directory.Exists(final))return Resolve(organization,reference).Descriptor;
            var descriptorBytes=JsonSerializer.SerializeToUtf8Bytes(asset.Descriptor,Json);
            if(descriptorBytes.Length>32_768)throw CustomPrintFontContract.Denied();
            CheckPublicationBudget(org,newFamily,
                (long)asset.Regular.Bytes.Length+(asset.Bold?.Bytes.Length??0)+descriptorBytes.Length);
            _=DirectoryPath(parent,true);
            var stage=Path.Combine(parent,".stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                Write(Path.Combine(stage,"regular.sfnt"),asset.Regular.Bytes);
                if(asset.Bold!=null)Write(Path.Combine(stage,"bold.sfnt"),asset.Bold.Bytes);
                Write(Path.Combine(stage,"descriptor.json"),descriptorBytes);
                try{Directory.Move(stage,final);}
                catch(IOException) when(Directory.Exists(final)){}
                return Resolve(organization,reference).Descriptor;
            }
            finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {throw CustomPrintFontContract.Denied();}
    }

    private static CustomPrintFontDescriptor ReadDescriptor(string folder,Guid organization,PrintFontReference reference)
    {
        var descriptor=JsonSerializer.Deserialize<CustomPrintFontDescriptor>(
            Read(Path.Combine(folder,"descriptor.json"),32_768),Json)??throw CustomPrintFontContract.Denied();
        CustomPrintFontContract.CheckDescriptor(organization,reference,descriptor);
        return descriptor;
    }

    private static void CheckFaceFile(string path)
    {
        if((File.GetAttributes(path)&(FileAttributes.ReparsePoint|FileAttributes.Directory))!=0||
            new FileInfo(path).Length is <1 or >CustomPrintFontContract.MaxFaceBytes)
            throw CustomPrintFontContract.Denied();
    }

    // List all retained versions, not an arbitrary "latest" inferred from a hash.
    // The catalog reads bounded metadata only; exact bytes are verified on Resolve.
    public IReadOnlyList<CustomPrintFontDescriptor> List(Guid organization,CancellationToken ct=default)
    {
        try
        {
            ct.ThrowIfCancellationRequested();
            if(organization==Guid.Empty)throw CustomPrintFontContract.Denied();
            var root=Root();
            if(!Directory.Exists(root)&&!File.Exists(root))return Array.Empty<CustomPrintFontDescriptor>();
            _=DirectoryPath(root,false);
            var org=Path.Combine(root,organization.ToString("N"));
            if(!Directory.Exists(org)&&!File.Exists(org))return Array.Empty<CustomPrintFontDescriptor>();
            _=DirectoryPath(org,false);
            using var publication=LockOrganization(org);
            var result=new List<CustomPrintFontDescriptor>();
            var families=0;
            foreach(var family in Directory.EnumerateFileSystemEntries(org))
            {
                ct.ThrowIfCancellationRequested();
                var name=Path.GetFileName(family);
                if(name==PublicationLock)continue;
                if(++families>1024||!name.StartsWith("custom-",StringComparison.Ordinal)||
                    !Guid.TryParseExact(name[7..],"N",out var id)||CustomPrintFontContract.FamilyId(id)!=name)
                    throw CustomPrintFontContract.Denied();
                _=DirectoryPath(family,false);
                foreach(var version in Directory.EnumerateFileSystemEntries(family))
                {
                    ct.ThrowIfCancellationRequested();
                    if(result.Count>=4096)throw CustomPrintFontContract.Denied();
                    var reference=new PrintFontReference(name,Path.GetFileName(version));
                    CustomPrintFontContract.CheckReference(reference);
                    _=DirectoryPath(version,false);
                    var descriptor=ReadDescriptor(version,organization,reference);
                    CheckFaceFile(Path.Combine(version,"regular.sfnt"));
                    if(descriptor.BoldSha256!=null)CheckFaceFile(Path.Combine(version,"bold.sfnt"));
                    var expected=descriptor.BoldSha256==null?2:3;
                    if(Directory.EnumerateFileSystemEntries(version).Take(expected+1).Count()!=expected)
                        throw CustomPrintFontContract.Denied();
                    result.Add(descriptor);
                }
            }
            ct.ThrowIfCancellationRequested();
            return result.OrderBy(x=>x.DisplayName,StringComparer.Ordinal)
                .ThenBy(x=>x.Reference.FamilyId,StringComparer.Ordinal)
                .ThenBy(x=>x.Reference.VersionId,StringComparer.Ordinal).ToArray();
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {throw CustomPrintFontContract.Denied();}
    }

    public CustomPrintFontAsset Resolve(Guid organization,PrintFontReference reference)
    {
        try
        {
            var folder=DirectoryPath(Path.Combine(Family(organization,reference,false),reference.VersionId),false);
            var descriptor=ReadDescriptor(folder,organization,reference);
            var regular=PrintFontBinaryContract.ValidateSanitized(
                Read(Path.Combine(folder,"regular.sfnt"),CustomPrintFontContract.MaxFaceBytes),CustomPrintFontContract.MaxFaceBytes);
            var bold=descriptor.BoldSha256==null?null:PrintFontBinaryContract.ValidateSanitized(
                Read(Path.Combine(folder,"bold.sfnt"),CustomPrintFontContract.MaxFaceBytes),CustomPrintFontContract.MaxFaceBytes);
            var verified=CustomPrintFontContract.Create(organization,descriptor.AuthorRoleGuid,
                CustomPrintFontContract.ParseFamily(reference),descriptor.DisplayName,descriptor.LicenseDeclaration,regular,bold);
            if(verified.Descriptor!=descriptor)throw CustomPrintFontContract.Denied();
            return verified;
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {throw CustomPrintFontContract.Denied();}
    }

    private static byte[] Read(string path,int max)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)throw CustomPrintFontContract.Denied();
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length<1||stream.Length>max)throw CustomPrintFontContract.Denied();
        var bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw CustomPrintFontContract.Denied();
        return bytes;
    }

    private static void Write(string path,byte[] bytes)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(bytes);
        stream.Flush(true);
    }
}
