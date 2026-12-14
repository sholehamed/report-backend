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
        var identity=Encoding.ASCII.GetBytes("print-font-v1:"+r.Sha256+":"+(b?.Sha256??"none"));
        var version=Convert.ToHexString(SHA256.HashData(identity)).ToLowerInvariant();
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
