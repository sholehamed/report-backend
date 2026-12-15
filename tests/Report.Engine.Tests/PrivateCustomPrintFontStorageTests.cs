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
    private static PrivateCustomPrintFontStorage Store(string root,bool enabled=true,
        int families=64,int versions=128,long bytes=512_000_000)=>new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Fonts:Storage:Enabled"]=enabled.ToString(),
            ["ReportExport:Fonts:Storage:Root"]=root,
            ["ReportExport:Fonts:Storage:MaxFamiliesPerOrganization"]=families.ToString(),
            ["ReportExport:Fonts:Storage:MaxVersionsPerOrganization"]=versions.ToString(),
            ["ReportExport:Fonts:Storage:MaxBytesPerOrganization"]=bytes.ToString()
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

    [Fact]
    public void FamilyAndVersionBudgetsPreserveExistingVersionsAndExactRetries()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var store=Store(root,families:1,versions:2);
            var first=store.Retain(org,role,family,"Name","rights",Face(1),null);
            Assert.Throws<ServiceExeption>(()=>store.Retain(org,role,Guid.NewGuid(),"Other","rights",Face(1),null));
            var second=store.Retain(org,role,family,"Name","rights",Face(2),null);
            var reopened=Store(root,families:1,versions:2);
            Assert.Throws<ServiceExeption>(()=>reopened.Retain(org,role,family,"Name","rights",Face(3),null));
            Assert.Equal(first,reopened.Retain(org,role,family,"Retry","rights",Face(1),null));
            Assert.Equal(second,reopened.Resolve(org,second.Reference).Descriptor);
            var other=Guid.NewGuid();
            Assert.Equal(other,reopened.Retain(other,role,Guid.NewGuid(),"Other org","rights",Face(3),null).OrganizationGuid);
            Assert.Single(Directory.GetDirectories(Path.Combine(root,org.ToString("N"))));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void ByteBudgetIncludesBothFacesAndDescriptorAcrossRestart()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var first=Store(root).Retain(org,role,family,"Name","rights",Face(1),Face(2));
            var directory=Path.Combine(root,org.ToString("N"),first.Reference.FamilyId,first.Reference.VersionId);
            var actual=Directory.EnumerateFiles(directory).Sum(f=>new FileInfo(f).Length);
            var store=Store(root,bytes:actual);
            Assert.Equal(first,store.Retain(org,role,family,"Name","rights",Face(1),Face(2)));
            Assert.Throws<ServiceExeption>(()=>store.Retain(org,role,family,"Name","rights",Face(3),null));
            Assert.Equal(first,store.Resolve(org,first.Reference).Descriptor);
            Assert.Single(Directory.GetDirectories(Path.GetDirectoryName(directory)!));
            Assert.Throws<ServiceExeption>(()=>Store(root,bytes:1).Retain(Guid.NewGuid(),role,family,"Name","rights",Face(1),null));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ParallelDistinctPublicationsCannotExceedVersionQuota()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var tasks=Enumerable.Range(1,8).Select(i=>Task.Run(()=>{
                try{return Store(root,versions:2).Retain(org,role,family,"Name","rights",Face((byte)i),null);}
                catch(ServiceExeption){return null;}
            })).ToArray();
            var results=await Task.WhenAll(tasks);
            Assert.Equal(2,results.Count(r=>r!=null));
            var directory=Path.Combine(root,org.ToString("N"),CustomPrintFontContract.FamilyId(family));
            Assert.Equal(2,Directory.GetDirectories(directory).Length);
            foreach(var saved in results.OfType<CustomPrintFontDescriptor>())
                Assert.Equal(saved,Store(root).Resolve(org,saved.Reference).Descriptor);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void AbandonedStageBlocksNewPublicationWithoutDeletingOldAssets()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var store=Store(root);
            var first=store.Retain(org,role,family,"Name","rights",Face(1),null);
            var stage=Path.Combine(root,org.ToString("N"),first.Reference.FamilyId,".stage-interrupted");
            Directory.CreateDirectory(stage);
            Assert.Throws<ServiceExeption>(()=>store.Retain(org,role,family,"Name","rights",Face(2),null));
            Assert.True(Directory.Exists(stage));
            Assert.Equal(first,store.Resolve(org,first.Reference).Descriptor);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void ListsOnlyOwnedImmutableVersionsWithStableOrderEvenAfterQuotaReduction()
    {
        var root=Root();var org=Guid.NewGuid();var other=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        try
        {
            var store=Store(root);
            Assert.Empty(store.List(org));
            Assert.False(Directory.Exists(root));
            var first=store.Retain(org,role,family,"Z","rights",Face(1),null);
            var second=store.Retain(org,role,family,"A","rights",Face(2),Face(3));
            var foreign=store.Retain(other,role,Guid.NewGuid(),"Other","rights",Face(1),null);
            var reopened=Store(root,families:1,versions:1,bytes:1);
            Assert.Equal(new[]{second,first},reopened.List(org));
            Assert.Equal(new[]{foreign},reopened.List(other));
            Assert.Empty(reopened.List(Guid.NewGuid()));
            Assert.Throws<ServiceExeption>(()=>reopened.List(Guid.Empty));
            Assert.Throws<ServiceExeption>(()=>Store(root,false).List(org));
            using var cancelled=new CancellationTokenSource();cancelled.Cancel();
            Assert.Throws<OperationCanceledException>(()=>reopened.List(org,cancelled.Token));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void CatalogRequiresCompleteFaceFilesAndResolveChecksActualBytes()
    {
        var root=Root();var org=Guid.NewGuid();var role=Guid.NewGuid();
        try
        {
            var store=Store(root);
            var saved=store.Retain(org,role,Guid.NewGuid(),"Name","rights",Face(1),Face(2));
            var dir=Path.Combine(root,org.ToString("N"),saved.Reference.FamilyId,saved.Reference.VersionId);
            File.WriteAllBytes(Path.Combine(dir,"regular.sfnt"),Face(3).Bytes);
            Assert.Equal(saved,Assert.Single(store.List(org)));
            Assert.Throws<ServiceExeption>(()=>store.Resolve(org,saved.Reference));
            File.Delete(Path.Combine(dir,"bold.sfnt"));
            Assert.Throws<ServiceExeption>(()=>store.List(org));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
