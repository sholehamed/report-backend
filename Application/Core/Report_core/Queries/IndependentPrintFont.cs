namespace Application.Core.Report_core.Queries;

// Trusted server-side font asset, not an HTTP DTO. Custom faces must come from
// the authorized sanitized-font service; format and bytes are never raw CSS.
public sealed class IndependentPrintFont
{
    public string RegularBase64 {get;}
    public string BoldBase64 {get;}
    public string RegularFormat {get;}
    public string BoldFormat {get;}
    public bool HasBold {get;}

    public IndependentPrintFont(byte[] regular,byte[] bold)
    {
        RegularBase64=EncodeWoff2(regular);
        BoldBase64=EncodeWoff2(bold);
        RegularFormat=BoldFormat="woff2";
        HasBold=true;
    }

    private IndependentPrintFont(SanitizedPrintFont regular,SanitizedPrintFont? bold)
    {
        var r=Verified(regular);
        var b=bold==null?null:Verified(bold);
        RegularBase64=Convert.ToBase64String(r.Bytes);
        RegularFormat=r.Format;
        HasBold=b!=null;
        BoldBase64=b==null?"":Convert.ToBase64String(b.Bytes);
        BoldFormat=b?.Format??r.Format;
    }

    public static IndependentPrintFont FromCustom(CustomPrintFontAsset asset)
    {
        if(asset==null||asset.Descriptor==null)throw CustomPrintFontContract.Denied();
        var d=asset.Descriptor;
        var verified=CustomPrintFontContract.Create(d.OrganizationGuid,d.AuthorRoleGuid,
            CustomPrintFontContract.ParseFamily(d.Reference),d.DisplayName,d.LicenseDeclaration,
            asset.Regular,asset.Bold);
        if(verified.Descriptor!=d)throw CustomPrintFontContract.Denied();
        return new(verified.Regular,verified.Bold);
    }

    private static SanitizedPrintFont Verified(SanitizedPrintFont face)
    {
        var verified=PrintFontBinaryContract.ValidateSanitized(face.Bytes,CustomPrintFontContract.MaxFaceBytes);
        if(verified.Format!=face.Format||verified.Sha256!=face.Sha256)throw CustomPrintFontContract.Denied();
        return verified;
    }

    private static string EncodeWoff2(byte[] bytes)
    {
        if(bytes==null||bytes.Length is <48 or >8_000_000||
            !bytes.AsSpan(0,4).SequenceEqual("wOF2"u8))
            throw new ArgumentException("Expected a validated WOFF2 font asset.");
        return Convert.ToBase64String(bytes);
    }
}
