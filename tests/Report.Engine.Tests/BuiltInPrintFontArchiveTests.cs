using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class BuiltInPrintFontArchiveTests
{
    private static PrintFontAsset Asset(byte version)
    {
        byte[] Bytes(byte value)
        {
            var bytes=new byte[48];Encoding.ASCII.GetBytes("wOF2").CopyTo(bytes,0);
            bytes[47]=value;return bytes;
        }
        return IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","وزیرمتن",
            new(Bytes(version),Bytes(255)));
    }

    private static string Root()=>Path.Combine(Path.GetTempPath(),"print-font-archive-"+Guid.NewGuid().ToString("N"));

    [Fact]
    public void RetainsPreviousVersionsAcrossProcessRestartAndMissingBundle()
    {
        var root=Root();
        try
        {
            var old=Asset(1);var next=Asset(2);
            var first=new BuiltInPrintFontArchive(root);
            Assert.Equal(old.Descriptor,first.Retain(old,"OFL old").Descriptor);
            Assert.Equal(next.Descriptor,first.Retain(next,"OFL new").Descriptor);
            var reopened=new BuiltInPrintFontArchive(root);
            Assert.Equal(old.Font.RegularBase64,reopened.Resolve(old.Descriptor.Reference).Font.RegularBase64);
            Assert.Equal(next.Font.RegularBase64,reopened.Resolve(next.Descriptor.Reference).Font.RegularBase64);
            var registry=new BundledPrintFontRegistry(new ConfigurationBuilder().AddInMemoryCollection(
                new Dictionary<string,string?>{
                    ["ReportExport:Pdf:BundleRoot"]=Path.Combine(root,"missing"),
                    ["ReportExport:Pdf:FontArchiveRoot"]=root
                }).Build());
            Assert.Empty(registry.List());
            Assert.Throws<ServiceExeption>(()=>registry.Default());
            Assert.Equal(old.Descriptor,registry.Resolve(old.Descriptor.Reference).Descriptor);
            Assert.Equal(next.Descriptor,registry.Resolve(next.Descriptor.Reference).Descriptor);
            Assert.Throws<ServiceExeption>(()=>registry.Resolve(new("unknown",old.Descriptor.Reference.VersionId)));
            Assert.Throws<ServiceExeption>(()=>registry.Resolve(new("vazirmatn",new string('0',64))));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public async Task ParallelPublicationIsIdempotentAndDoesNotOverwriteLicense()
    {
        var root=Root();
        try
        {
            var asset=Asset(1);
            var jobs=Enumerable.Range(0,8).Select(_=>Task.Run(()=>
                new BuiltInPrintFontArchive(root).Retain(asset,"original license"))).ToArray();
            var results=await Task.WhenAll(jobs);
            Assert.All(results,a=>Assert.Equal(asset.Descriptor,a.Descriptor));
            var archive=new BuiltInPrintFontArchive(root);
            archive.Retain(asset,"replacement license");
            var family=Path.Combine(root,asset.Descriptor.Reference.FamilyId);
            var directory=Assert.Single(Directory.GetDirectories(family));
            Assert.Equal("original license",File.ReadAllText(Path.Combine(directory,"license.txt")));
            Assert.Equal(asset.Font.BoldBase64,archive.Resolve(asset.Descriptor.Reference).Font.BoldBase64);
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void DetectsTamperedAssetsAndNeverRepairsByOverwriting()
    {
        var root=Root();
        try
        {
            var asset=Asset(1);var archive=new BuiltInPrintFontArchive(root);
            archive.Retain(asset,"license");
            var folder=Path.Combine(root,asset.Descriptor.Reference.FamilyId,asset.Descriptor.Reference.VersionId);
            var path=Path.Combine(folder,"regular.woff2");
            File.WriteAllBytes(path,new byte[48]);
            Assert.ThrowsAny<Exception>(()=>archive.Resolve(asset.Descriptor.Reference));
            Assert.ThrowsAny<Exception>(()=>archive.Retain(asset,"license"));
            Assert.Equal(new byte[48],File.ReadAllBytes(path));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }

    [Fact]
    public void RejectsUntrustedCustomMetadataAndPathTraversal()
    {
        var root=Root();
        try
        {
            var archive=new BuiltInPrintFontArchive(root);
            var asset=Asset(1);
            Assert.Throws<InvalidDataException>(()=>archive.Retain(asset with{
                Descriptor=asset.Descriptor with{BuiltIn=false}
            },"license"));
            Assert.Throws<ServiceExeption>(()=>archive.Resolve(new("../outside",asset.Descriptor.Reference.VersionId)));
            Assert.False(Directory.Exists(root));
        }
        finally{if(Directory.Exists(root))Directory.Delete(root,true);}
    }
}
