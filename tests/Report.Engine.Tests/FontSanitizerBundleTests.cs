using System.Security.Cryptography;
using System.Text.Json;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class FontSanitizerBundleTests
{
    private static string Root()=>Path.Combine(Path.GetTempPath(),"ots-bundle-"+Guid.NewGuid().ToString("N"));
    private static string Executable=>OperatingSystem.IsWindows()?"ots-sanitize.exe":"ots-sanitize";
    private static string Runtime=>OperatingSystem.IsWindows()?"win-x64":"linux-x64";
    private static void Manifest(string root,string runtime,params string[] files)
    {
        var assets=files.Select(f=>new FontSanitizerBundleFile(f,
            Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(Path.Combine(root,f)))).ToLowerInvariant())).ToArray();
        File.WriteAllText(Path.Combine(root,FontSanitizerBundle.ManifestName),JsonSerializer.Serialize(
            new FontSanitizerBundleManifest(1,runtime,Executable,assets),new JsonSerializerOptions(JsonSerializerDefaults.Web)));
    }

    [Fact]
    public void RequiresMatchingPlatformCompleteUnlinkedAssetsAndHashes()
    {
        if(!OperatingSystem.IsWindows()&&!OperatingSystem.IsLinux())return;
        if(System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture!=System.Runtime.InteropServices.Architecture.X64)return;
        var root=Root();Directory.CreateDirectory(root);
        try
        {
            var executable=Path.Combine(root,Executable);
            File.WriteAllText(executable,"fixture, not executable code");
            File.WriteAllText(Path.Combine(root,"LICENSE.txt"),"fixture license");
            if(OperatingSystem.IsLinux())File.SetUnixFileMode(executable,UnixFileMode.UserRead|UnixFileMode.UserExecute);
            Manifest(root,Runtime,Executable,"LICENSE.txt");
            Assert.Equal(executable,FontSanitizerBundle.Load(root));
            File.WriteAllText(Path.Combine(root,"extra.dll"),"unexpected");
            Assert.Throws<InvalidDataException>(()=>FontSanitizerBundle.Load(root));
            File.Delete(Path.Combine(root,"extra.dll"));
            Manifest(root,"unsupported",Executable,"LICENSE.txt");
            Assert.Throws<InvalidDataException>(()=>FontSanitizerBundle.Load(root));
            Manifest(root,Runtime,Executable,"LICENSE.txt");
            File.WriteAllText(Path.Combine(root,"LICENSE.txt"),"changed license");
            Assert.Throws<InvalidDataException>(()=>FontSanitizerBundle.Load(root));
            Assert.Throws<InvalidDataException>(()=>FontSanitizerBundle.Load("relative"));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task PackagedSanitizerExecutesWithoutExecutableOverride()
    {
        var bundle=Environment.GetEnvironmentVariable("REPORT_FONT_OTS_BUNDLE");
        var sample=Environment.GetEnvironmentVariable("REPORT_FONT_SAMPLE");
        if(string.IsNullOrEmpty(bundle)||string.IsNullOrEmpty(sample))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_FONT_REQUIRE_BUNDLE"));
            return;
        }
        var root=Root();Directory.CreateDirectory(root);
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Fonts:Sanitizer:Enabled"]="true",
                ["ReportExport:Fonts:Sanitizer:BundleRoot"]=bundle,
                ["ReportExport:Fonts:Sanitizer:WorkRoot"]=root
            }).Build();
            var launcher=Environment.GetEnvironmentVariable("REPORT_FONT_OTS_LAUNCHER");
            if(Environment.GetEnvironmentVariable("REPORT_FONT_REQUIRE_ISOLATION")=="true")
            {
                Assert.False(string.IsNullOrWhiteSpace(launcher));
                config["ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"]="true";
            }
            if(!string.IsNullOrWhiteSpace(launcher))
                config["ReportExport:Fonts:Sanitizer:IsolationLauncherPath"]=launcher;
            var service=new OtsPrintFontSanitizer(config);
            await using var input=File.OpenRead(sample);
            var result=await service.SanitizeAsync(input);
            PersianPrintFontCoverage.Require(result);
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }
}
