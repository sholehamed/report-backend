namespace Application.Core.Report_core.Queries;

// Only deployment-verified font assets in this increment; not an upload DTO.
public sealed class IndependentPrintFont
{
    public string RegularBase64 {get;}
    public string BoldBase64 {get;}

    public IndependentPrintFont(byte[] regular,byte[] bold)
    {
        RegularBase64=Encode(regular);
        BoldBase64=Encode(bold);
    }

    private static string Encode(byte[] bytes)
    {
        if(bytes==null||bytes.Length is <48 or >8_000_000||
            !bytes.AsSpan(0,4).SequenceEqual("wOF2"u8))
            throw new ArgumentException("Expected a validated WOFF2 font asset.");
        return Convert.ToBase64String(bytes);
    }
}
