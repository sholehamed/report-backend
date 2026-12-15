using System.Buffers.Binary;
using System.Security.Cryptography;

namespace Application.Core.Report_core.Queries;

// Post-OTS coverage policy for static custom fonts. A cmap mapping is necessary,
// but not sufficient to certify shaping, visual quality or all Unicode coverage.
public static class PersianPrintFontCoverage
{
    private const string Required="آابپتثجچحخدذرزژسشصضطظعغفقکگلمنوهیءأؤئإةيكةَُِٔ ۰۱۲۳۴۵۶۷۸۹٠١٢٣٤٥٦٧٨٩0123456789ABCDEFGHIJKLMNOPQRSTUVWXYZabcdefghijklmnopqrstuvwxyz،؛؟";
    private static readonly int[] Characters=Required.Distinct().Select(c=>(int)c).ToArray();

    private static ushort U16(ReadOnlySpan<byte> b,int offset)
    {
        if(offset<0||offset>b.Length-2)throw PrintFontBinaryContract.Denied();
        return BinaryPrimitives.ReadUInt16BigEndian(b[offset..]);
    }
    private static uint U32(ReadOnlySpan<byte> b,int offset)
    {
        if(offset<0||offset>b.Length-4)throw PrintFontBinaryContract.Denied();
        return BinaryPrimitives.ReadUInt32BigEndian(b[offset..]);
    }
    private static ReadOnlySpan<byte> Slice(ReadOnlySpan<byte> b,uint offset,uint length)
    {
        if((ulong)offset+length>(ulong)b.Length)throw PrintFontBinaryContract.Denied();
        return b.Slice((int)offset,(int)length);
    }

    public static void Require(SanitizedPrintFont font)
    {
        if(font?.Bytes==null||font.Bytes.Length<12||font.Bytes.Length>CustomPrintFontContract.MaxFaceBytes||
            font.Sha256!=Convert.ToHexString(SHA256.HashData(font.Bytes)).ToLowerInvariant())
            throw PrintFontBinaryContract.Denied();
        var bytes=font.Bytes.AsSpan();
        ReadOnlySpan<byte> cmap=default,maxp=default;
        var count=U16(bytes,4);
        if(12L+16L*count>bytes.Length)throw PrintFontBinaryContract.Denied();
        for(var i=0;i<count;i++)
        {
            var entry=bytes.Slice(12+i*16,16);
            if(entry[..4].SequenceEqual("cmap"u8))cmap=Slice(bytes,U32(entry,8),U32(entry,12));
            if(entry[..4].SequenceEqual("maxp"u8))maxp=Slice(bytes,U32(entry,8),U32(entry,12));
        }
        var glyphCount=U16(maxp,4);
        if(glyphCount<2||U16(cmap,0)!=0)throw PrintFontBinaryContract.Denied();
        var records=U16(cmap,2);
        if(records is <1 or >128||4L+8L*records>cmap.Length)throw PrintFontBinaryContract.Denied();
        // Check a complete Unicode mapping, not a union of unrelated subtables.
        var seen=new HashSet<uint>();
        for(var i=0;i<records;i++)
        {
            var p=4+i*8;
            var platform=U16(cmap,p);var encoding=U16(cmap,p+2);
            if(!(platform==0||platform==3&&encoding is 1 or 10))continue;
            var offset=U32(cmap,p+4);
            if(offset<4L+8L*records||offset>(uint)cmap.Length-2)throw PrintFontBinaryContract.Denied();
            if(!seen.Add(offset))continue;
            var table=cmap[(int)offset..];
            var format=U16(table,0);
            if(format==4&&Covers4(table,glyphCount))return;
            if(format==12&&Covers12(table,glyphCount))return;
        }
        throw PrintFontBinaryContract.Denied();
    }

    private static bool Covers4(ReadOnlySpan<byte> table,int glyphCount)
    {
        table=Slice(table,0,U16(table,2));
        var doubled=U16(table,6);
        if(doubled<2||doubled%2!=0||16L+4L*doubled>table.Length)throw PrintFontBinaryContract.Denied();
        var n=doubled/2;
        var end=14;var start=16+2*n;var delta=start+2*n;var range=delta+2*n;
        var previous=-1;
        for(var i=0;i<n;i++)
        {
            var first=U16(table,start+2*i);var last=U16(table,end+2*i);
            if(first>last||first<=previous)throw PrintFontBinaryContract.Denied();
            previous=last;
            var displacement=U16(table,range+2*i);
            if(displacement!=0)
            {
                var begin=range+2*i+displacement;
                if(displacement%2!=0||begin<range+2*n||begin+2L*(last-first)+2>table.Length)
                    throw PrintFontBinaryContract.Denied();
            }
        }
        foreach(var cp in Characters)
        {
            var lo=0;var hi=n-1;var glyph=0;
            while(lo<=hi)
            {
                var i=(lo+hi)/2;
                var first=U16(table,start+2*i);var last=U16(table,end+2*i);
                if(cp<first){hi=i-1;continue;}
                if(cp>last){lo=i+1;continue;}
                var d=U16(table,delta+2*i);var r=U16(table,range+2*i);
                if(r==0)glyph=(cp+d)&0xffff;
                else
                {
                    glyph=U16(table,range+2*i+r+2*(cp-first));
                    if(glyph!=0)glyph=(glyph+d)&0xffff;
                }
                break;
            }
            if(glyph<=0||glyph>=glyphCount)return false;
        }
        return true;
    }

    private static bool Covers12(ReadOnlySpan<byte> table,int glyphCount)
    {
        table=Slice(table,0,U32(table,4));
        var n=U32(table,12);
        if(n==0||n>65536||16L+12L*n>table.Length)throw PrintFontBinaryContract.Denied();
        long previous=-1;
        for(var i=0;i<(int)n;i++)
        {
            var p=16+i*12;
            var first=U32(table,p);var last=U32(table,p+4);var glyph=U32(table,p+8);
            if(first>last||first<=previous||last>0x10ffff||
                (ulong)glyph+last-first>=(ulong)glyphCount)throw PrintFontBinaryContract.Denied();
            previous=last;
        }
        foreach(var cp in Characters)
        {
            var lo=0;var hi=(int)n-1;ulong glyph=0;
            while(lo<=hi)
            {
                var i=(lo+hi)/2;var p=16+i*12;
                var first=U32(table,p);var last=U32(table,p+4);
                if(cp<first){hi=i-1;continue;}
                if(cp>last){lo=i+1;continue;}
                glyph=(ulong)U32(table,p+8)+(uint)cp-first;break;
            }
            if(glyph==0||glyph>=(ulong)glyphCount)return false;
        }
        return true;
    }
}
