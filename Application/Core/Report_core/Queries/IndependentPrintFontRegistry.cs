using System.Security.Cryptography;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record PrintFontReference(string FamilyId,string VersionId);
public sealed record PrintFontDescriptor(PrintFontReference Reference,string DisplayName,
    bool BuiltIn,bool HasBold,string RegularSha256,string BoldSha256);
public sealed record PrintFontAsset(PrintFontDescriptor Descriptor,IndependentPrintFont Font);

// Server-side boundary. Implementations must authorize the caller's organization
// before resolving custom assets. Only immutable, validated bytes may be returned.
public interface IIndependentPrintFontRegistry
{
    IReadOnlyList<PrintFontDescriptor> List();
    PrintFontAsset Resolve(PrintFontReference reference);
    PrintFontAsset Default();
}

public static class IndependentPrintFontRegistryContract
{
    public const string DefaultFamily="vazirmatn";
    private static ServiceExeption Denied()=>new("فونت انتخاب‌شده معتبر نیست یا در دسترس نیست.");

    public static PrintFontReference Reference(string family,string version)
    {
        if(string.IsNullOrEmpty(family)||family.Length>64||
            family.Any(c=>!(c is >= 'a' and <= 'z' or >= '0' and <= '9' or '-'))||
            string.IsNullOrEmpty(version)||version.Length!=64||
            version.Any(c=>!(c is >= 'a' and <= 'f' or >= '0' and <= '9')))
            throw Denied();
        return new(family,version);
    }

    // Hash both faces in a fixed order using their binary hashes, not names or paths.
    public static PrintFontAsset CreateBuiltIn(string family,string displayName,IndependentPrintFont font)
    {
        if(font==null||!font.HasBold||font.RegularFormat!="woff2"||font.BoldFormat!="woff2")throw Denied();
        var regular=SHA256.HashData(Convert.FromBase64String(font.RegularBase64));
        var bold=SHA256.HashData(Convert.FromBase64String(font.BoldBase64));
        var version=Convert.ToHexString(SHA256.HashData(regular.Concat(bold).ToArray())).ToLowerInvariant();
        var reference=Reference(family,version);
        return new(new(reference,displayName,true,true,Convert.ToHexString(regular).ToLowerInvariant(),
            Convert.ToHexString(bold).ToLowerInvariant()),font);
    }

    public static void RequireMatch(PrintFontReference requested,PrintFontAsset asset)
    {
        Reference(requested.FamilyId,requested.VersionId);
        if(requested!=asset.Descriptor.Reference)throw Denied();
    }
}
