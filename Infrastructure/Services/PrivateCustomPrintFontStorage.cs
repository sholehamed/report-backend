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

    public CustomPrintFontDescriptor Retain(Guid organization,Guid role,Guid family,string displayName,
        string licenseDeclaration,SanitizedPrintFont regular,SanitizedPrintFont? bold)
    {
        try
        {
            _=Root();
            var asset=CustomPrintFontContract.Create(organization,role,family,displayName,licenseDeclaration,regular,bold);
            var reference=asset.Descriptor.Reference;
            var parent=Family(organization,reference,true);
            var final=Path.Combine(parent,reference.VersionId);
            if(Directory.Exists(final))return Resolve(organization,reference).Descriptor;
            var stage=Path.Combine(parent,".stage-"+Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(stage);
            try
            {
                Write(Path.Combine(stage,"regular.sfnt"),asset.Regular.Bytes);
                if(asset.Bold!=null)Write(Path.Combine(stage,"bold.sfnt"),asset.Bold.Bytes);
                Write(Path.Combine(stage,"descriptor.json"),JsonSerializer.SerializeToUtf8Bytes(asset.Descriptor,Json));
                try{Directory.Move(stage,final);}
                catch(IOException) when(Directory.Exists(final)){}
                return Resolve(organization,reference).Descriptor;
            }
            finally{if(Directory.Exists(stage))Directory.Delete(stage,true);}
        }
        catch(Exception ex) when(ex is IOException or UnauthorizedAccessException or JsonException or ArgumentException or NotSupportedException)
        {throw CustomPrintFontContract.Denied();}
    }

    public CustomPrintFontAsset Resolve(Guid organization,PrintFontReference reference)
    {
        try
        {
            var folder=DirectoryPath(Path.Combine(Family(organization,reference,false),reference.VersionId),false);
            var descriptor=JsonSerializer.Deserialize<CustomPrintFontDescriptor>(
                Read(Path.Combine(folder,"descriptor.json"),32_768),Json)??throw CustomPrintFontContract.Denied();
            if(descriptor.OrganizationGuid!=organization||descriptor.Reference!=reference||
                (descriptor.BoldFormat==null)!=(descriptor.BoldSha256==null))throw CustomPrintFontContract.Denied();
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
