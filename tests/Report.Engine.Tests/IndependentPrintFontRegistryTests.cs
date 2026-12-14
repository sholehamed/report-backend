using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentPrintFontRegistryTests
{
    private static byte[] Font(byte variant)
    {
        // Structural fixture only. Real font loading is covered by package acceptance.
        var bytes=new byte[48];
        Encoding.ASCII.GetBytes("wOF2").CopyTo(bytes,0);
        bytes[47]=variant;
        return bytes;
    }

    [Fact]
    public void IdentityPinsBothFacesIndependentlyOfDisplayName()
    {
        var first=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","وزیرمتن",new(Font(1),Font(2)));
        var renamed=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","Other label",new(Font(1),Font(2)));
        var changed=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","وزیرمتن",new(Font(1),Font(3)));
        var reordered=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","وزیرمتن",new(Font(2),Font(1)));
        Assert.Equal(first.Descriptor.Reference,renamed.Descriptor.Reference);
        Assert.NotEqual(first.Descriptor.Reference,changed.Descriptor.Reference);
        Assert.NotEqual(first.Descriptor.Reference,reordered.Descriptor.Reference);
        Assert.Equal(first.Descriptor.RegularSha256,changed.Descriptor.RegularSha256);
        Assert.NotEqual(first.Descriptor.BoldSha256,changed.Descriptor.BoldSha256);
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.RequireMatch(first.Descriptor.Reference,changed));
    }

    [Theory]
    [InlineData("../outside")]
    [InlineData("Vazirmatn")]
    [InlineData("x/y")]
    [InlineData("")]
    public void InvalidFamilyCannotBecomeAssetPath(string family)
        =>Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.Reference(family,new string('a',64)));

    [Fact]
    public void VersionRequiresCanonicalSha256()
    {
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.Reference("vazirmatn","latest"));
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.Reference("vazirmatn",new string('A',64)));
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.Reference("vazirmatn",new string('g',64)));
        Assert.Equal(new string('a',64),IndependentPrintFontRegistryContract.Reference("vazirmatn",new string('a',64)).VersionId);
    }

    [Fact]
    public void MissingBundleDoesNotInventDefaultOrSubstituteFont()
    {
        var root=Path.Combine(Path.GetTempPath(),Guid.NewGuid().ToString("N"));
        var registry=Registry(root);
        Assert.Empty(registry.List());
        Assert.Throws<ServiceExeption>(()=>registry.Default());
        Assert.Throws<ServiceExeption>(()=>registry.Resolve(new("vazirmatn",new string('a',64))));
    }

    [Fact]
    public void RegistryReturnsVerifiedBytesAndRejectsUnknownVersions()
    {
        if(!OperatingSystem.IsWindows()&&!OperatingSystem.IsLinux())return;
        var root=Path.Combine(Path.GetTempPath(),"font-registry-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            ReportPdfBundleAsset Asset(string relative,byte[] content)
            {
                var path=Path.Combine(root,relative);
                Directory.CreateDirectory(Path.GetDirectoryName(path)!);
                File.WriteAllBytes(path,content);
                return new(relative,Convert.ToHexString(SHA256.HashData(content)));
            }
            var browser=Asset("Browsers/chromium-1/"+(OperatingSystem.IsWindows()?"chrome.exe":"chrome"),new byte[]{1,2,3});
            if(OperatingSystem.IsLinux())File.SetUnixFileMode(Path.Combine(root,browser.Path),
                UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            var regular=Asset("Fonts/Vazirmatn/Regular.woff2",Font(1));
            var bold=Asset("Fonts/Vazirmatn/Bold.woff2",Font(2));
            var license=Asset("Fonts/Vazirmatn/OFL.txt",Encoding.UTF8.GetBytes("test license"));
            var runtime=(OperatingSystem.IsWindows()?"win":"linux")+"-"+RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var manifest=new ReportPdfBundleManifest(1,runtime,browser,regular,bold,license);
            File.WriteAllText(Path.Combine(root,ReportPdfBundle.ManifestName),JsonSerializer.Serialize(manifest,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            var registry=Registry(root);
            var listed=Assert.Single(registry.List());
            Assert.True(listed.BuiltIn);
            Assert.Equal("vazirmatn",listed.Reference.FamilyId);
            var resolved=registry.Resolve(listed.Reference);
            Assert.Equal(listed,registry.Default().Descriptor);
            Assert.Equal(Font(1),Convert.FromBase64String(resolved.Font.RegularBase64));
            Assert.Equal(Font(2),Convert.FromBase64String(resolved.Font.BoldBase64));
            Assert.Throws<ServiceExeption>(()=>registry.Resolve(new("unknown",listed.Reference.VersionId)));
            Assert.Throws<ServiceExeption>(()=>registry.Resolve(new("vazirmatn",new string('0',64))));
            File.WriteAllBytes(Path.Combine(root,bold.Path),Font(3));
            Assert.Throws<ServiceExeption>(()=>Registry(root).List());
            // Existing immutable in-process asset remains stable until deployment restart.
            Assert.Equal(Font(2),Convert.FromBase64String(registry.Resolve(listed.Reference).Font.BoldBase64));
        }
        finally{Directory.Delete(root,true);}
    }

    private static BundledPrintFontRegistry Registry(string root)=>new(
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Pdf:BundleRoot"]=root
        }).Build());
}
