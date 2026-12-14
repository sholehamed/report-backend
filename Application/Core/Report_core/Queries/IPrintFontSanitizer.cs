using System.Buffers.Binary;
using System.Security.Cryptography;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record SanitizedPrintFont(byte[] Bytes,string Format,string Sha256);

public interface IPrintFontSanitizer
{
    Task<SanitizedPrintFont> SanitizeAsync(Stream input,CancellationToken ct=default);
}

// Cheap bounds checks are not a replacement for the external sanitizer.
public static class PrintFontBinaryContract
{
    public static ServiceExeption Denied()=>new("فایل فونت معتبر نیست یا امکان استفاده از آن وجود ندارد.");

    public static void CheckInput(ReadOnlySpan<byte> bytes,int maxExpanded)
    {
        if(bytes.Length<12||maxExpanded<12)throw Denied();
        var magic=bytes[..4];
        if(magic.SequenceEqual("wOFF"u8)||magic.SequenceEqual("wOF2"u8))
        {
            var min=magic.SequenceEqual("wOFF"u8)?44:48;
            if(bytes.Length<min||BinaryPrimitives.ReadUInt32BigEndian(bytes[8..])!=(uint)bytes.Length||
                BinaryPrimitives.ReadUInt32BigEndian(bytes[16..])>(uint)maxExpanded||
                BinaryPrimitives.ReadUInt32BigEndian(bytes[16..])<12||!SfntMagic(bytes.Slice(4,4)))
                throw Denied();
        }
        else if(!SfntMagic(magic)||bytes.Length>maxExpanded)throw Denied();
    }

    private static bool SfntMagic(ReadOnlySpan<byte> bytes)
        =>bytes.SequenceEqual(new byte[]{0,1,0,0})||bytes.SequenceEqual("OTTO"u8);

    // Check the sanitizer's SFNT output, reject variable fonts and fonts whose
    // embedding flags prohibit the intended PDF/preview embedding policy.
    public static SanitizedPrintFont ValidateSanitized(byte[] bytes,int maxExpanded)
    {
        if(bytes.Length<12||bytes.Length>maxExpanded||!SfntMagic(bytes.AsSpan(0,4)))throw Denied();
        var span=bytes.AsSpan();
        var tables=BinaryPrimitives.ReadUInt16BigEndian(span[4..]);
        if(tables==0||12L+16L*tables>span.Length)throw Denied();
        var seen=new HashSet<uint>();var hasOs2=false;var hasCmap=false;
        for(var i=0;i<tables;i++)
        {
            var entry=span.Slice(12+16*i,16);
            var tag=BinaryPrimitives.ReadUInt32BigEndian(entry);
            var offset=BinaryPrimitives.ReadUInt32BigEndian(entry[8..]);
            var length=BinaryPrimitives.ReadUInt32BigEndian(entry[12..]);
            if(!seen.Add(tag)||offset<12L+16L*tables||(long)offset+length>span.Length)throw Denied();
            if(entry[..4].SequenceEqual("fvar"u8))throw Denied();
            if(entry[..4].SequenceEqual("cmap"u8))hasCmap=length>=4;
            if(entry[..4].SequenceEqual("OS/2"u8))
            {
                if(length<10)throw Denied();
                var fsType=BinaryPrimitives.ReadUInt16BigEndian(span.Slice((int)offset+8,2));
                // Conservative: require installable or editable embedding, allow
                // subsetting, and reject reserved/restricted/bitmap-only flags.
                if(fsType!=0&&fsType!=8)throw Denied();
                hasOs2=true;
            }
        }
        if(!hasOs2||!hasCmap)throw Denied();
        return new(bytes.ToArray(),span[..4].SequenceEqual("OTTO"u8)?"otf":"ttf",
            Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant());
    }
}
