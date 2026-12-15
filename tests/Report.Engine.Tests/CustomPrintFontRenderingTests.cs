using System.Buffers.Binary;
using System.Diagnostics;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontRenderingTests
{
    private static SanitizedPrintFont Face(bool otf=false)
    {
        var bytes=new byte[60];
        if(otf)Encoding.ASCII.GetBytes("OTTO").CopyTo(bytes,0);else bytes[1]=1;
        BinaryPrimitives.WriteUInt16BigEndian(bytes.AsSpan(4),2);
        void Table(int index,string tag,int offset,int size)
        {
            var entry=bytes.AsSpan(12+16*index,16);
            Encoding.ASCII.GetBytes(tag).CopyTo(entry);
            BinaryPrimitives.WriteUInt32BigEndian(entry[8..],(uint)offset);
            BinaryPrimitives.WriteUInt32BigEndian(entry[12..],(uint)size);
        }
        Table(0,"OS/2",44,10);Table(1,"cmap",54,6);
        return PrintFontBinaryContract.ValidateSanitized(bytes,1024);
    }

    private static CustomPrintFontAsset Asset(SanitizedPrintFont regular,SanitizedPrintFont? bold=null)
        =>CustomPrintFontContract.Create(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid(),
            "Font sample","embedding rights",regular,bold);

    private static IndependentPdfDocument Document()=>new("گزارش",new[]{
        new IndependentPdfDataset("نمونه",new[]{new IndependentPdfColumn(120,"start")},1,
            new[]{new IndependentPdfCell(0,0,1,1,"HEADER")},true,
            new IReadOnlyList<string?>[]{new string?[]{"سلام، REPORT-FONT-123"}},null,1)});

    [Fact]
    public void WritesExactRegularAndBoldBytesWithFixedFormats()
    {
        var asset=Asset(Face(),Face(true));
        var selected=IndependentPrintFont.FromCustom(asset);
        Assert.True(selected.HasBold);
        using var html=new StringWriter();
        IndependentReportPrintHtml.Write(Document(),html,font:selected);
        var text=html.ToString();
        Assert.Contains("data:font/ttf;base64,"+Convert.ToBase64String(asset.Regular.Bytes)+") format('truetype');font-weight:400",text);
        Assert.Contains("data:font/otf;base64,"+Convert.ToBase64String(asset.Bold!.Bytes)+") format('opentype');font-weight:700",text);
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","test",selected));
    }

    [Fact]
    public void RegularOnlyDoesNotInventBoldAssetAndChangedBytesAreRejected()
    {
        var asset=Asset(Face());
        var selected=IndependentPrintFont.FromCustom(asset);
        Assert.False(selected.HasBold);
        using var html=new StringWriter();
        IndependentReportPrintHtml.Write(Document(),html,font:selected);
        Assert.DoesNotContain("font-weight:700",html.ToString());
        asset.Regular.Bytes[^1]=1;
        Assert.Throws<ServiceExeption>(()=>IndependentPrintFont.FromCustom(asset));
    }

    [Fact]
    public async Task SanitizedRealFontIsEmbeddedInTextPdf()
    {
        var ots=Environment.GetEnvironmentVariable("REPORT_FONT_OTS");
        var sample=Environment.GetEnvironmentVariable("REPORT_FONT_SAMPLE");
        var chrome=Environment.GetEnvironmentVariable("REPORT_FONT_CHROME");
        if(string.IsNullOrEmpty(ots)||string.IsNullOrEmpty(sample)||string.IsNullOrEmpty(chrome))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_FONT_REQUIRE_RENDER"));
            return;
        }
        var root=Path.Combine(Path.GetTempPath(),"custom-font-render-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Fonts:Sanitizer:Enabled"]="true",
                ["ReportExport:Fonts:Sanitizer:ExecutablePath"]=ots,
                ["ReportExport:Fonts:Sanitizer:WorkRoot"]=root,
                ["ReportExport:Pdf:Enabled"]="true",
                ["ReportExport:Pdf:ExecutablePath"]=chrome,
                ["ReportExport:Pdf:ChromiumSandbox"]="false"
            }).Build();
            var sanitizer=new OtsPrintFontSanitizer(config);
            await using var input=File.OpenRead(sample);
            var face=await sanitizer.SanitizeAsync(input);
            var selected=IndependentPrintFont.FromCustom(Asset(face));
            await using var renderer=new ChromiumReportPdfRenderer(config);
            var pdf=await renderer.RenderWithFontAsync(Document(),selected);
            var path=Path.Combine(root,"test.pdf");
            await File.WriteAllBytesAsync(path,pdf);
            async Task<string> Run(string command,params string[] args)
            {
                using var process=new Process{StartInfo=new ProcessStartInfo{
                    FileName=command,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true}};
                foreach(var arg in args)process.StartInfo.ArgumentList.Add(arg);
                Assert.True(process.Start());
                var output=process.StandardOutput.ReadToEndAsync();
                var error=process.StandardError.ReadToEndAsync();
                using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try{await process.WaitForExitAsync(timeout.Token);}
                catch(OperationCanceledException){process.Kill(true);throw;}
                Assert.True(process.ExitCode==0,await error);
                return await output;
            }
            var fonts=await Run("pdffonts",path);
            Assert.Contains(fonts.Split('\n'),line=>line.Contains("DejaVuSans",StringComparison.OrdinalIgnoreCase)&&
                line.Split(' ',StringSplitOptions.RemoveEmptyEntries).Count(s=>s=="yes")>=2);
            var text=await Run("pdftotext","-layout",path,"-");
            Assert.Contains("REPORT-FONT-123",text);
            Assert.Contains("س",text);
        }
        finally{Directory.Delete(root,true);}
    }
}
