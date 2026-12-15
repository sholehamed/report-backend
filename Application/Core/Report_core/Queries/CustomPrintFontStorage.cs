using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record CustomPrintFontDescriptor(Guid OrganizationGuid,Guid AuthorRoleGuid,
    PrintFontReference Reference,string DisplayName,string LicenseDeclaration,
    string RegularFormat,string RegularSha256,string? BoldFormat,string? BoldSha256);
public sealed record CustomPrintFontAsset(CustomPrintFontDescriptor Descriptor,
    SanitizedPrintFont Regular,SanitizedPrintFont? Bold);

// Internal storage boundary: organization and author role must be obtained from
// authenticated server context, never bound directly to an HTTP request.
public interface ICustomPrintFontStorage
{
    CustomPrintFontDescriptor Retain(Guid organization,Guid role,Guid family,string displayName,
        string licenseDeclaration,SanitizedPrintFont regular,SanitizedPrintFont? bold);
    CustomPrintFontAsset Resolve(Guid organization,PrintFontReference reference);
    IReadOnlyList<CustomPrintFontDescriptor> List(Guid organization,CancellationToken ct=default);
}

public static class CustomPrintFontContract
{
    public const int MaxFaceBytes=64_000_000;
    public static ServiceExeption Denied()=>new("فونت اختصاصی معتبر نیست یا در دسترس نیست.");

    public static string FamilyId(Guid family)
    {
        if(family==Guid.Empty)throw Denied();
        return "custom-"+family.ToString("N");
    }

    public static void CheckReference(PrintFontReference reference)
    {
        if(reference==null)throw Denied();
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        if(!reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal)||
            !Guid.TryParseExact(reference.FamilyId[7..],"N",out var id)||
            FamilyId(id)!=reference.FamilyId)throw Denied();
    }

    private static string Text(string value,int max)
    {
        if(string.IsNullOrWhiteSpace(value)||value.Length>max||value.Any(char.IsControl))throw Denied();
        return value.Trim();
    }

    private static SanitizedPrintFont Freeze(SanitizedPrintFont value)
    {
        if(value?.Bytes==null||value.Bytes.Length>MaxFaceBytes)throw Denied();
        var checkedFace=PrintFontBinaryContract.ValidateSanitized(value.Bytes.ToArray(),MaxFaceBytes);
        if(checkedFace.Format!=value.Format||checkedFace.Sha256!=value.Sha256)throw Denied();
        return checkedFace;
    }

    private static string Version(string regularHash,string? boldHash)
    {
        var identity=Encoding.ASCII.GetBytes("print-font-v1:"+regularHash+":"+(boldHash??"none"));
        return Convert.ToHexString(SHA256.HashData(identity)).ToLowerInvariant();
    }

    // Metadata validation does not substitute for rehashing actual assets on Resolve.
    public static void CheckDescriptor(Guid organization,PrintFontReference reference,CustomPrintFontDescriptor descriptor)
    {
        CheckReference(reference);
        if(descriptor==null||organization==Guid.Empty||descriptor.OrganizationGuid!=organization||
            descriptor.AuthorRoleGuid==Guid.Empty||descriptor.Reference!=reference||
            Text(descriptor.DisplayName,256)!=descriptor.DisplayName||
            Text(descriptor.LicenseDeclaration,2048)!=descriptor.LicenseDeclaration||
            descriptor.RegularFormat is not ("ttf" or "otf")||
            (descriptor.BoldFormat==null)!=(descriptor.BoldSha256==null)||
            (descriptor.BoldFormat!=null&&descriptor.BoldFormat is not ("ttf" or "otf")))
            throw Denied();
        _=IndependentPrintFontRegistryContract.Reference(reference.FamilyId,descriptor.RegularSha256);
        if(descriptor.BoldSha256!=null)
            _=IndependentPrintFontRegistryContract.Reference(reference.FamilyId,descriptor.BoldSha256);
        if(reference.VersionId!=Version(descriptor.RegularSha256,descriptor.BoldSha256))throw Denied();
    }

    public static CustomPrintFontAsset Create(Guid organization,Guid role,Guid family,string displayName,
        string licenseDeclaration,SanitizedPrintFont regular,SanitizedPrintFont? bold)
    {
        if(organization==Guid.Empty||role==Guid.Empty)throw Denied();
        var familyId=FamilyId(family);
        displayName=Text(displayName,256);
        licenseDeclaration=Text(licenseDeclaration,2048);
        var r=Freeze(regular);var b=bold==null?null:Freeze(bold);
        // Content identity includes face presence and order; label/license are
        // immutable metadata of the first publication of these exact bytes.
        var version=Version(r.Sha256,b?.Sha256);
        var reference=IndependentPrintFontRegistryContract.Reference(familyId,version);
        return new(new(organization,role,reference,displayName,licenseDeclaration,
            r.Format,r.Sha256,b?.Format,b?.Sha256),r,b);
    }

    public static Guid ParseFamily(PrintFontReference reference)
    {
        CheckReference(reference);
        return Guid.ParseExact(reference.FamilyId[7..],"N");
    }
}
