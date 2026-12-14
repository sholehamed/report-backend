using System.Buffers.Binary;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class PrivateCustomPrintFontStorageTests
{
    // Structural fixtures only. OTS acceptance separately validates real fonts.
    private static SanitizedPrintFont Face(byte variant)
    {
        var bytes=new byte[60];bytes[1]=1;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4),2);
        void Table(int index,string tag,int offset,int size)
        {
            var entry=bytes.AsSpan(12+16*index,16);
            Encoding.ASCII.GetBytes(tag).CopyTo(entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..],(uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..],(uint)size);
        }
        Table(0,"OS/2",44,10);Table(1,"cmap",54,6);
        bytes[59]=variant;
        return PrintFontBinaryContract.ValidateSanitized(bytes,1024);
    }

    private static string Root()=>Path.Combine(Path.GetTempPath(),"custom-font-"+Guid.NewGuid().ToString("N"));
    private static PrivateCustomPrintFontStorage Store(string root,bool enabled=true)=>new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Fonts:Storage:Enabled"]=enabled.ToString(),
            ["ReportExport:Fonts:Storage:Root"]=root
        }).Build());

    [Fact]
    public void RetainsVersionsAndEnforcesOrganizationBoundaryAfterRestart()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var store=Store(root);
            var first=store.Retain(org,role,family,"فونت نمونه","license",Face(1),null);
            var second=store.Retain(org,role,family,"فونت نمونه","license",Face(1),Face(2));
            Assert.Equal(first.Reference.FamilyId,second.Reference.FamilyId);
            Assert.NotEqual(first.Reference.VersionId,second.Reference.VersionId);
            var reopened=Store(root);
            Assert.Null(reopened.Resolve(org,first.Reference).Bold);
            Assert.Equal(Face(2).Bytes,reopened.Resolve(org,second.Reference).Bold!.Bytes);
            Assert.Throws<ServiceExeption>(()=>reopened.Resolve(Guid.NewGuid(),first.Reference));
            Assert.Throws<ServiceExeption>(()=>reopened.Resolve(Guid.Empty,first.Reference));
            Assert.Throws<ServiceExeption>(()=>reopened.Resolve(org,new("vazirmatn",first.Reference.VersionId)));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ParallelSameVersionPublicationDoesNotOverwriteMetadata()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var tasks=Enumerable.Range(0,8).Select(_=>Task.Run(()=>Store(root).Retain(
                org,role,family,"Original","original rights",Face(1),Face(2)))).ToArray();
            var results=await Task.WhenAll(tasks);
            Assert.All(results,d=>Assert.Equal(results[0],d));
            var retry=Store(root).Retain(org,Guid.NewGuid(),family,"Replacement","replacement rights",Face(1),Face(2));
            Assert.Equal(results[0],retry);
            var directory=Path.Combine(root,org.ToString("N"),retry.Reference.FamilyId);
            Assert.Single(Directory.GetDirectories(directory));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void RejectsChangedBytesWithoutOverwritingStoredVersion()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var store=Store(root);
            var saved=store.Retain(org,role,family,"Original","rights",Face(1),null);
            var path=Path.Combine(root,org.ToString("N"),saved.Reference.FamilyId,saved.Reference.VersionId,"regular.sfnt");
            File.WriteAllBytes(path,Face(2).Bytes);
            Assert.Throws<ServiceExeption>(()=>store.Resolve(org,saved.Reference));
            Assert.Throws<ServiceExeption>(()=>store.Retain(org,role,family,"Original","rights",Face(1),null));
            Assert.Equal(Face(2).Bytes,File.ReadAllBytes(path));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void RejectsDisabledStorageUnverifiedHashesAndInvalidReferences()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            Assert.Throws<ServiceExeption>(()=>Store(root,false).Retain(org,role,family,"Name","rights",Face(1),null));
            var invalid=Face(1) with{Sha256=new string('0',64)};
            Assert.Throws<ServiceExeption>(()=>Store(root).Retain(org,role,family,"Name","rights",invalid,null));
            Assert.Throws<ServiceExeption>(()=>Store(root).Retain(org,role,family,"Name","",Face(1),null));
            Assert.Throws<ServiceExeption>(()=>Store(root).Resolve(org,new("../escape",new string('a',64))));
            Assert.False(Directory.Exists(root));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
