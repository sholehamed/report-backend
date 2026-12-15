using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class PrintFontSanitizerTests
{
    // Structural fixtures exercise only the post-sanitizer policy.
    private static byte[] Sfnt(ushort fsType=0,bool variable=false)
    {
        var count=variable?3:2;
        var start=12+16*count;
        var bytes=new byte[start+18];
        bytes[1]=1;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4),(ushort)count);
        void Table(int index,string tag,int offset,int size)
        {
            var entry=bytes.AsSpan(12+16*index,16);
            Encoding.ASCII.GetBytes(tag).CopyTo(entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..],(uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..],(uint)size);
        }
        Table(0,"OS/2",start,10);
        Table(1,"cmap",start+10,4);
        if(variable)Table(2,"fvar",start+14,4);
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(start+8),fsType);
        return bytes;
    }

    [Fact]
    public void RejectsUnknownCollectionsAndInvalidCompressedSizes()
    {
        Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.CheckInput(new byte[48],1024));
        var collection=new byte[48];Encoding.ASCII.GetBytes("ttcf").CopyTo(collection,0);
        Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.CheckInput(collection,1024));
        var compressed=new byte[48];Encoding.ASCII.GetBytes("wOF2").CopyTo(compressed,0);compressed[5]=1;
        BinaryPrimitives.WriteUInt32BigEndian(compressed.AsSpan(8),48);
        BinaryPrimitives.WriteUInt32BigEndian(compressed.AsSpan(16),1025);
        Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.CheckInput(compressed,1024));
        BinaryPrimitives.WriteUInt32BigEndian(compressed.AsSpan(16),100);
        PrintFontBinaryContract.CheckInput(compressed,1024);
    }

    [Theory]
    [InlineData(2)]
    [InlineData(4)]
    [InlineData(256)]
    [InlineData(512)]
    public void RejectsRestrictedOrIncompatibleEmbedding(int flags)
        =>Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.ValidateSanitized(Sfnt((ushort)flags),1024));

    [Fact]
    public void RejectsVariableAndOutOfBoundsTablesAndReturnsExactHash()
    {
        Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.ValidateSanitized(Sfnt(variable:true),1024));
        var malformed=Sfnt();
        BinaryPrimitives.WriteUInt32BigEndian(malformed.AsSpan(20),uint.MaxValue);
        Assert.Throws<ServiceExeption>(()=>PrintFontBinaryContract.ValidateSanitized(malformed,1024));
        var original=Sfnt(8);
        var accepted=PrintFontBinaryContract.ValidateSanitized(original,1024);
        Assert.Equal("ttf",accepted.Format);
        Assert.Equal(Convert.ToHexString(SHA256.HashData(original)).ToLowerInvariant(),accepted.Sha256);
        original[0]=255;
        Assert.Equal(0,accepted.Bytes[0]);
    }


    // Synthetic Unicode mapping fixtures test coverage only, not rendering or OTS.
    private static SanitizedPrintFont CoverageFace(bool format12,bool missing=false,bool malformed=false)
    {
        const int start=60;
        var length=format12?28:32;
        var bytes=new byte[start+16+12+length];
        bytes[1]=1;
        void W16(int offset,ushort value)=>BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(offset),value);
        void W32(int offset,uint value)=>BinaryPrimitives.WriteUInt32BigEndian(bytes.AsSpan(offset),value);
        W16(4,3);
        void Table(int index,string tag,int offset,int size)
        {
            Encoding.ASCII.GetBytes(tag).CopyTo(bytes,12+16*index);
            W32(20+16*index,(uint)offset);W32(24+16*index,(uint)size);
        }
        Table(0,"OS/2",start,10);
        Table(1,"maxp",start+10,6);
        Table(2,"cmap",start+16,12+length);
        W32(start+10,0x00005000);W16(start+14,4096);
        var cmap=start+16;W16(cmap+2,1);W16(cmap+4,3);
        W16(cmap+6,(ushort)(format12?10:1));W32(cmap+8,12);
        var p=cmap+12;
        if(format12)
        {
            W16(p,12);W32(p+4,(uint)length);W32(p+12,1);
            W32(p+16,32);W32(p+20,missing?127u:0x6ffu);
            W32(p+24,malformed?4096u:32u);
        }
        else
        {
            W16(p,4);W16(p+2,(ushort)length);W16(p+6,4);
            W16(p+14,(ushort)(missing?127:0x6ff));W16(p+16,0xffff);
            W16(p+20,32);W16(p+22,0xffff);W16(p+26,1);
            W16(p+28,(ushort)(malformed?2:0));
        }
        return PrintFontBinaryContract.ValidateSanitized(bytes,1024);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PersianCoverageRequiresCompleteUnicodeMapAndValidGlyphIndices(bool format12)
    {
        PersianPrintFontCoverage.Require(CoverageFace(format12));
        Assert.Throws<ServiceExeption>(()=>PersianPrintFontCoverage.Require(CoverageFace(format12,missing:true)));
        Assert.Throws<ServiceExeption>(()=>PersianPrintFontCoverage.Require(CoverageFace(format12,malformed:true)));
        var changed=CoverageFace(format12);changed.Bytes[^1]^=1;
        Assert.Throws<ServiceExeption>(()=>PersianPrintFontCoverage.Require(changed));
    }

    private static IConfiguration Config(Dictionary<string,string?> values)
        =>new ConfigurationBuilder().AddInMemoryCollection(values).Build();

    [Fact]
    public async Task DisabledAndCanceledRequestsDoNotStartSanitizer()
    {
        var service=new OtsPrintFontSanitizer(Config(new()));
        using var input=new MemoryStream(Sfnt());
        await Assert.ThrowsAsync<ServiceExeption>(()=>service.SanitizeAsync(input));
        using var ct=new CancellationTokenSource();ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>service.SanitizeAsync(input,ct.Token));
    }

    [Fact]
    public async Task ProvisionedOtsAcceptsRealStaticFontAndRejectsMalformedInput()
    {
        var executable=Environment.GetEnvironmentVariable("REPORT_FONT_OTS");
        var font=Environment.GetEnvironmentVariable("REPORT_FONT_SAMPLE");
        if(string.IsNullOrEmpty(executable)||string.IsNullOrEmpty(font))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_FONT_REQUIRE_LIVE"));
            return;
        }
        var root=Path.Combine(Path.GetTempPath(),"ots-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var service=new OtsPrintFontSanitizer(Config(new(){
                ["ReportExport:Fonts:Sanitizer:Enabled"]="true",
                ["ReportExport:Fonts:Sanitizer:ExecutablePath"]=executable,
                ["ReportExport:Fonts:Sanitizer:WorkRoot"]=root
            }));
            await using var input=File.OpenRead(font);
            var result=await service.SanitizeAsync(input);
            Assert.True(result.Bytes.Length>1000);
            Assert.Equal(64,result.Sha256.Length);
            PersianPrintFontCoverage.Require(result);
            using var invalid=new MemoryStream(Sfnt());
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.SanitizeAsync(invalid));
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }
}
