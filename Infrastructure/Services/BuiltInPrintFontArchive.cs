using System.Text.Json;
using System.Security.Cryptography;
using System.Text;
using Application.Core.Report_core.Queries;

namespace Infrastructure.Services;

// Internal archive for trusted built-in assets only. No user upload or delete API.
// The deployment identity must own this private persistent directory; other users
// must not have write access. Published versions are never overwritten.
public sealed class BuiltInPrintFontArchive
{
    private readonly string root;
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private sealed record ArchiveMetadata(PrintFontDescriptor Descriptor,string LicenseSha256);

    public BuiltInPrintFontArchive(string root)
    {
        if(string.IsNullOrWhiteSpace(root)||!Path.IsPathFullyQualified(root))
            throw new InvalidDataException("Font archive root must be absolute.");
        this.root=Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if(Path.GetPathRoot(this.root)==this.root)throw new InvalidDataException("Font archive cannot be a volume root.");
    }

    private static void CheckDirectory(string path,bool create)
    {
        if(create)Directory.CreateDirectory(path);
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Linked font archive directories are not supported.");
    }

    private string Family(string family,bool create)
    {
        CheckDirectory(root,create);
        var path=Path.Combine(root,family);
        CheckDirectory(path,create);
        return path;
    }

    public PrintFontAsset Retain(PrintFontAsset asset,string license)
    {
        var reference=asset.Descriptor.Reference;
        var licenseBytes=Encoding.UTF8.GetBytes(license);
        if(licenseBytes.Length is <1 or >1_000_000)throw new InvalidDataException("Invalid font license.");
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        if(!asset.Descriptor.BuiltIn)throw new InvalidDataException("Only built-in font assets may be archived.");
        var verified=IndependentPrintFontRegistryContract.CreateBuiltIn(reference.FamilyId,asset.Descriptor.DisplayName,asset.Font);
        if(verified.Descriptor!=asset.Descriptor)throw new InvalidDataException("Font asset metadata mismatch.");
        var family=Family(reference.FamilyId,true);
        var final=Path.Combine(family,reference.VersionId);
        if(Directory.Exists(final))return Resolve(reference);
        var staging=Path.Combine(family,".stage-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(staging);
        try
        {
            Write(Path.Combine(staging,"regular.woff2"),Convert.FromBase64String(asset.Font.RegularBase64));
            Write(Path.Combine(staging,"bold.woff2"),Convert.FromBase64String(asset.Font.BoldBase64));
            Write(Path.Combine(staging,"license.txt"),licenseBytes);
            Write(Path.Combine(staging,"descriptor.json"),JsonSerializer.SerializeToUtf8Bytes(
                new ArchiveMetadata(asset.Descriptor,Convert.ToHexString(SHA256.HashData(licenseBytes))),Json));
            try{Directory.Move(staging,final);}
            catch(IOException) when(Directory.Exists(final)){/* Another process published the same immutable version. */}
            return Resolve(reference);
        }
        finally
        {
            if(Directory.Exists(staging))Directory.Delete(staging,true);
        }
    }

    public PrintFontAsset Resolve(PrintFontReference reference)
    {
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        var path=Path.Combine(Family(reference.FamilyId,false),reference.VersionId);
        CheckDirectory(path,false);
        var metadata=JsonSerializer.Deserialize<ArchiveMetadata>(Read(Path.Combine(path,"descriptor.json"),16_384),Json)
            ??throw new InvalidDataException("Missing font descriptor.");
        var descriptor=metadata.Descriptor??throw new InvalidDataException("Missing font descriptor.");
        if(!Convert.ToHexString(SHA256.HashData(Read(Path.Combine(path,"license.txt"),1_000_000)))
            .Equals(metadata.LicenseSha256,StringComparison.OrdinalIgnoreCase))throw new InvalidDataException("Archived font license checksum mismatch.");
        if(!descriptor.BuiltIn||descriptor.Reference!=reference||string.IsNullOrWhiteSpace(descriptor.DisplayName)||
            descriptor.DisplayName.Length>256||descriptor.DisplayName.Any(char.IsControl))
            throw new InvalidDataException("Invalid font descriptor.");
        var font=new IndependentPrintFont(Read(Path.Combine(path,"regular.woff2"),8_000_000),
            Read(Path.Combine(path,"bold.woff2"),8_000_000));
        var verified=IndependentPrintFontRegistryContract.CreateBuiltIn(reference.FamilyId,descriptor.DisplayName,font);
        if(verified.Descriptor!=descriptor)throw new InvalidDataException("Archived font checksum mismatch.");
        return verified;
    }

    private static byte[] Read(string path,int max)
    {
        if((File.GetAttributes(path)&FileAttributes.ReparsePoint)!=0)
            throw new InvalidDataException("Linked font archive files are not supported.");
        using var stream=new FileStream(path,FileMode.Open,FileAccess.Read,FileShare.Read);
        if(stream.Length<1||stream.Length>max)throw new InvalidDataException("Font archive asset exceeds budget.");
        var bytes=new byte[(int)stream.Length];
        stream.ReadExactly(bytes);
        if(stream.ReadByte()!=-1)throw new InvalidDataException("Font archive asset changed during read.");
        return bytes;
    }

    private static void Write(string path,byte[] content)
    {
        using var stream=new FileStream(path,FileMode.CreateNew,FileAccess.Write,FileShare.None);
        stream.Write(content);
        stream.Flush(true);
    }
}
