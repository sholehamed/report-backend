using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPdfBundleTests
{
    [Fact]
    public void ManifestResolvesLocalAssetsAndRejectsChangedBytesAndTraversal()
    {
        if(!OperatingSystem.IsWindows()&&!OperatingSystem.IsLinux())return;
        var root=Path.Combine(Path.GetTempPath(),"pdf-bundle-"+Guid.NewGuid().ToString("N"));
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
            var font=new byte[48];Encoding.ASCII.GetBytes("wOF2").CopyTo(font,0);
            var regular=Asset("Fonts/Vazirmatn/Regular.woff2",font);
            var bold=Asset("Fonts/Vazirmatn/Bold.woff2",font);
            var license=Asset("Fonts/Vazirmatn/OFL.txt",Encoding.UTF8.GetBytes("test license"));
            var runtime=(OperatingSystem.IsWindows()?"win":"linux")+"-"+RuntimeInformation.ProcessArchitecture.ToString().ToLowerInvariant();
            var manifest=new ReportPdfBundleManifest(1,runtime,browser,regular,bold,license);
            void Save(ReportPdfBundleManifest m)=>File.WriteAllText(Path.Combine(root,ReportPdfBundle.ManifestName),JsonSerializer.Serialize(m,new JsonSerializerOptions(JsonSerializerDefaults.Web)));
            Save(manifest);
            var result=ReportPdfBundle.Load(root);
            Assert.Equal(Path.GetFullPath(Path.Combine(root,browser.Path)),Path.GetFullPath(result.Executable));
            using var html=new StringWriter();
            IndependentReportPrintHtml.Write(Document(),html,font:result.Font);
            Assert.Contains("data:font/woff2;base64,"+Convert.ToBase64String(font),html.ToString());
            Assert.Contains("font-family:ReportBundled",html.ToString());
            Save(manifest with{Regular=regular with{Path="Fonts/../outside.woff2"}});
            Assert.Throws<InvalidDataException>(()=>ReportPdfBundle.Load(root));
            Save(manifest);
            File.WriteAllBytes(Path.Combine(root,regular.Path),new byte[48]);
            Assert.Throws<InvalidDataException>(()=>ReportPdfBundle.Load(root));
        }
        finally{Directory.Delete(root,true);}
    }

    private static IndependentPdfDocument Document()=>new("گزارش",new[]{
        new IndependentPdfDataset("نمونه",new[]{new IndependentPdfColumn(120,"start")},1,
            new[]{new IndependentPdfCell(0,0,1,1,"نام")},true,
            new IReadOnlyList<string?>[]{new string?[]{"سلام، نرم‌افزار ۱۲۳"}},null,1)});

    [Fact]
    public async Task PackagedBrowserRendersWithEmbeddedRegularAndBoldWithoutExplicitExecutable()
    {
        var root=Environment.GetEnvironmentVariable("REPORT_PDF_BUNDLE_ROOT");
        if(string.IsNullOrEmpty(root))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_PDF_REQUIRE_BUNDLE"));
            return;
        }
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Pdf:Enabled"]="true",
            ["ReportExport:Pdf:BundleRoot"]=root,
            ["ReportExport:Pdf:ChromiumSandbox"]=Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true"
        }).Build();
        await using var renderer=new ChromiumReportPdfRenderer(config);
        var pdf=await renderer.RenderAsync(Document());
        Assert.Equal("%PDF-",Encoding.ASCII.GetString(pdf,0,5));
        Assert.True(pdf.Length>1000);
    }
}
