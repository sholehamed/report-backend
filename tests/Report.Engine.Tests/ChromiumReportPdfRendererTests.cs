using System.Diagnostics;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class ChromiumReportPdfRendererTests
{
    private static IndependentPdfDocument Document()
    {
        var cols=new[]{new IndependentPdfColumn(120,"start"),new IndependentPdfColumn(120,"end")};
        var heads=new[]{new IndependentPdfCell(0,0,1,2,"REPORT-HEADER"),
            new IndependentPdfCell(1,0,1,1,"نام"),new IndependentPdfCell(1,1,1,1,"Value")};
        var rows=Enumerable.Range(1,104).Select(i=>(IReadOnlyList<string?>)new string?[]{
            "سلام","ROW"+i.ToString("D3")}).ToArray();
        var summary=new IndependentPdfSummary(104,Array.Empty<IndependentPdfKey>(),
            new[]{new IndependentPdfCell(0,0,1,2,"TOTAL-104")});
        return new("گزارش",new[]{new IndependentPdfDataset("مجموعه",cols,2,heads,true,rows,
            new("dataset",1,new[]{summary}),100)});
    }
    private static IConfiguration Config(params (string Key,string? Value)[] values)
        =>new ConfigurationBuilder().AddInMemoryCollection(values.Select(v=>
            new KeyValuePair<string,string?>(v.Key,v.Value))).Build();

    [Fact]
    public async Task DisabledAndUnprovisionedRenderersFailWithoutStartingBrowser()
    {
        await using var disabled=new ChromiumReportPdfRenderer(Config());
        await Assert.ThrowsAsync<ServiceExeption>(()=>disabled.RenderAsync(Document()));
        await using var missing=new ChromiumReportPdfRenderer(Config(
            ("ReportExport:Pdf:Enabled","true"),("ReportExport:Pdf:ExecutablePath","not-an-absolute-path")));
        await Assert.ThrowsAsync<ServiceExeption>(()=>missing.RenderAsync(Document()));
        using var ct=new CancellationTokenSource();ct.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>disabled.RenderAsync(Document(),ct.Token));
    }

    [Fact]
    public async Task ProvisionedBrowserProducesSearchableMultiPagePdfAndCanBeReused()
    {
        // The dedicated PDF acceptance workflow requires these variables.
        // Ordinary engine builds do not download or launch Chromium.
        var executable=Environment.GetEnvironmentVariable("REPORT_PDF_CHROMIUM");
        var required=Environment.GetEnvironmentVariable("REPORT_PDF_REQUIRE_LIVE")=="true";
        if(string.IsNullOrWhiteSpace(executable))
        {
            Assert.False(required,"REPORT_PDF_CHROMIUM must point to a provisioned browser.");
            return;
        }
        Assert.True(File.Exists(executable));
        await using var renderer=new ChromiumReportPdfRenderer(Config(
            ("ReportExport:Pdf:Enabled","true"),("ReportExport:Pdf:ExecutablePath",executable),
            ("ReportExport:Pdf:MaxConcurrentRenders","1"),
            ("ReportExport:Pdf:ChromiumSandbox",Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true")));
        var dir=Path.Combine(Path.GetTempPath(),"report-pdf-test-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            for(var i=0;i<2;i++)
            {
                var bytes=await renderer.RenderAsync(Document());
                Assert.Equal("%PDF-",Encoding.ASCII.GetString(bytes,0,5));
                var file=Path.Combine(dir,i+".pdf");
                await File.WriteAllBytesAsync(file,bytes);
                using var process=new Process{StartInfo=new ProcessStartInfo{
                    FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                    RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8
                }};
                process.StartInfo.ArgumentList.Add("-layout");
                process.StartInfo.ArgumentList.Add(file);
                process.StartInfo.ArgumentList.Add("-");
                Assert.True(process.Start());
                var output=process.StandardOutput.ReadToEndAsync();
                var error=process.StandardError.ReadToEndAsync();
                using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30));
                try{await process.WaitForExitAsync(budget.Token);}
                catch(OperationCanceledException){process.Kill(true);throw;}
                Assert.True(process.ExitCode==0,await error);
                var txt=await output;
                for(var row=1;row<=104;row++)Assert.Contains("ROW"+row.ToString("D3"),txt);
                Assert.Contains("TOTAL-104",txt);
                Assert.True(txt.Split("REPORT-HEADER",StringSplitOptions.None).Length>2,"Header must repeat over multiple printed pages.");
                // Poppler may emit RTL runs in visual order and insert bidi controls.
                // Require extracted Persian glyphs, not just a page image.
                Assert.Contains("س",txt);Assert.Contains("ل",txt);Assert.Contains("م",txt);
            }
        }
        finally{Directory.Delete(dir,true);}
    }
}
