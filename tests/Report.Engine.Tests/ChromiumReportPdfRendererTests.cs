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

    private static IndependentLayoutPreview Sample()
    {
        var report=Guid.NewGuid();var dataset=Guid.NewGuid();
        var columns=new[]{new CustomQueryVerifiedColumn(1,"نام",231,"nvarchar",100,0,0,true),
            new CustomQueryVerifiedColumn(2,"مقدار",231,"nvarchar",100,0,0,true)};
        var schema=new IndependentDatasetSchema(dataset,columns);
        var leaf=new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(columns[1]),120,"end");
        var layout=new ReportTableLayout(1,Guid.NewGuid(),dataset,new[]{leaf},
            new[]{new TableHeaderNode(Guid.NewGuid(),"SAMPLE-HEADER",leaf.ColumnGuid,Array.Empty<TableHeaderNode>())},true);
        var header=ReportTableLayoutContract.Compile(layout,schema);
        var footerCell=new TableFooterCell(Guid.NewGuid(),leaf.ColumnGuid,1,"aggregate",Operation:"countRows");
        var footer=new ReportTableFooter(1,layout.TableGuid,dataset,"dataset",null,new[]{new TableFooterRow(new[]{footerCell})});
        var rendered=new IndependentRenderedTable(header,footer,null,
            new[]{new TableFooterValue(footerCell.CellGuid,0,0,1,"aggregate","FULL-TOTAL-104")},Array.Empty<TableGroupSubtotal>());
        var rows=Enumerable.Range(1,100).Select(i=>(IReadOnlyList<string?>)new string?[]{"OMITTED-COLUMN","SAMPLE-"+i.ToString("D3")}).ToArray();
        return new(report,Guid.NewGuid(),new(report,"گزارش",new[]{new IndependentDatasetPreview(dataset,"نمونه",columns,rows,true)}),
            new[]{rendered});
    }

    [Fact]
    public void PrintPreviewProjectsAuthorizedSampleAndNeverRelabelsFullTotals()
    {
        var settings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait"};
        var doc=IndependentPrintPdfPreview.Build(Sample(),settings);
        Assert.Equal(settings,doc.PrintSettings);
        Assert.StartsWith("پیش‌نمایش چاپ",doc.Title);
        var dataset=Assert.Single(doc.Datasets);
        Assert.Contains("ردیف‌های بیشتر",dataset.Label);
        Assert.Contains("خروجی کامل",dataset.Label);
        Assert.Equal(100,dataset.Rows.Count);
        Assert.Equal("SAMPLE-100",Assert.Single(dataset.Rows[^1]));
        Assert.Single(dataset.Columns);
        Assert.Null(dataset.Footer);
        var source=Sample();
        var table=Assert.Single(source.Tables);
        var visible=table with{Footer=table.Footer! with{Scope="visibleRows"},
            Cells=new[]{table.Cells[0] with{Value="100"}}};
        var visibleDoc=IndependentPrintPdfPreview.Build(source with{Tables=new[]{visible}},null);
        Assert.Equal("visibleRows",visibleDoc.Datasets[0].Footer!.Scope);
        Assert.Equal("100",Assert.Single(Assert.Single(visibleDoc.Datasets[0].Footer!.Summaries).Cells).Text);
    }

    [Fact]
    public async Task ProvisionedBrowserPrintsSampleWithProposedPageSettings()
    {
        var executable=Environment.GetEnvironmentVariable("REPORT_PDF_CHROMIUM");
        if(string.IsNullOrWhiteSpace(executable))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_PDF_REQUIRE_LIVE"));
            return;
        }
        await using var renderer=new ChromiumReportPdfRenderer(Config(
            ("ReportExport:Pdf:Enabled","true"),("ReportExport:Pdf:ExecutablePath",executable),
            ("ReportExport:Pdf:ChromiumSandbox",Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true")));
        var settings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait",BodySizePt=12};
        var pdf=await renderer.RenderAsync(IndependentPrintPdfPreview.Build(Sample(),settings));
        var dir=Path.Combine(Path.GetTempPath(),"print-preview-"+Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var path=Path.Combine(dir,"preview.pdf");
            await File.WriteAllBytesAsync(path,pdf);
            using var process=new Process{StartInfo=new ProcessStartInfo{
                FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8}};
            process.StartInfo.ArgumentList.Add("-layout");
            process.StartInfo.ArgumentList.Add(path);
            process.StartInfo.ArgumentList.Add("-");
            Assert.True(process.Start());
            var output=process.StandardOutput.ReadToEndAsync();
            var error=process.StandardError.ReadToEndAsync();
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try{await process.WaitForExitAsync(budget.Token);}
            catch(OperationCanceledException){process.Kill(true);throw;}
            Assert.True(process.ExitCode==0,await error);
            var text=await output;
            for(var i=1;i<=100;i++)Assert.Contains("SAMPLE-"+i.ToString("D3"),text);
            Assert.DoesNotContain("SAMPLE-101",text);
            Assert.DoesNotContain("OMITTED-COLUMN",text);
            Assert.DoesNotContain("FULL-TOTAL-104",text);
        }
        finally{Directory.Delete(dir,true);}
    }
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ProvisionedBrowserAssemblesStreamingChunksInOrderWithSearchableText(bool managed)
    {
        var executable=Environment.GetEnvironmentVariable("REPORT_PDF_CHROMIUM");
        if(string.IsNullOrWhiteSpace(executable))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_PDF_REQUIRE_LIVE"));
            return;
        }
        // The existing Linux native acceptance job installs poppler-utils.
        var unite="/usr/bin/pdfunite";
        var info="/usr/bin/pdfinfo";
        Assert.True(File.Exists(unite));Assert.True(File.Exists(info));
        var root=Directory.CreateTempSubdirectory("report-pdf-assembly-").FullName;
        try
        {
            var config=Config(
                ("ReportExport:Pdf:Enabled","true"),
                ("ReportExport:Pdf:ExecutablePath",executable),
                ("ReportExport:Pdf:ChromiumSandbox",Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true"),
                ("ReportExport:Jobs:Spool:Enabled","true"),
                ("ReportExport:Jobs:Spool:Root",root),
                ("ReportExport:Jobs:StreamingPdf:Enabled","true"),
                ("ReportExport:Jobs:StreamingPdf:AssemblyEnabled","true"),
                ("ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk","5"),
                ("ReportExport:Jobs:StreamingPdf:WorkingRoot",root),
                ("ReportExport:Jobs:StreamingPdf:PdfUnitePath",unite),
                ("ReportExport:Jobs:StreamingPdf:PdfInfoPath",info));
            var checker=new IndependentPdfPageMerger(config);
            if(managed)
            {
                config["ReportExport:Pdf:BundleRoot"]=root;
                config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]=null;
                config["ReportExport:Jobs:StreamingPdf:PdfInfoPath"]=null;
            }
            var storage=new IndependentExportRowSpoolStorage(config);
            var chunks=new IndependentStreamingPdfChunks(new IndependentExternalGroupEvaluator(
                new IndependentExportExternalSort(storage,config),config),config);
            var assembly=new IndependentStreamingPdf(chunks,config,allowManagedFallback:managed);
            await using var renderer=new ChromiumReportPdfRenderer(config);
            var cols=new[]{new CustomQueryVerifiedColumn(1,"نام",231,"nvarchar",100,0,0,true),
                new CustomQueryVerifiedColumn(2,"مقدار",231,"nvarchar",100,0,0,true)};
            var id=Guid.NewGuid();
            var layoutCols=cols.Select(c=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(c),120,"start")).ToArray();
            var table=new ReportTableLayout(1,Guid.NewGuid(),id,layoutCols,
                layoutCols.Select((c,i)=>new TableHeaderNode(Guid.NewGuid(),cols[i].Label,c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
            var footerCell=new TableFooterCell(Guid.NewGuid(),layoutCols[0].ColumnGuid,2,"aggregate",Operation:"countRows");
            var footer=new ReportTableFooter(1,table.TableGuid,id,"dataset",null,new[]{new TableFooterRow(new[]{footerCell})});
            await using(var rows=await storage.Capture(2,async(sink,ct)=>{
                for(var i=1;i<=17;i++)await sink(new[]{"سلام","CHUNKROW"+i.ToString("D3")},ct);
                return 17;
            }))
            await using(var snapshot=new IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",Guid.NewGuid(),
                    new IndependentLayoutDocument(1,new[]{new IndependentTableDesign(table,footer)})
                    {PrintSettings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait"}}),
                new[]{new IndependentSpooledDataset(new(id,"مجموعه",cols),rows)}))
            {
                var path=Path.Combine(root,"assembled.pdf");
                int rendered=0,expectedPages=0;
                async Task<byte[]> Render(IndependentPdfDocument doc,CancellationToken ct)
                {
                    var bytes=await renderer.RenderAsync(doc,ct);
                    rendered++;
                    var partPath=Path.Combine(root,"verify-part.pdf");
                    try
                    {
                        await File.WriteAllBytesAsync(partPath,bytes,ct);
                        expectedPages+=await checker.Pages(partPath,ct);
                    }
                    finally{File.Delete(partPath);}
                    return bytes;
                }
                await using(var output=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                {
                    await assembly.Render(snapshot,output,Render);
                    Assert.Equal(0L,output.Position);
                }
                Assert.Equal(5,rendered);
                Assert.Equal(expectedPages,await checker.Pages(path));
                using var process=new Process{StartInfo=new ProcessStartInfo{
                    FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                    RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8}};
                process.StartInfo.ArgumentList.Add("-layout");
                process.StartInfo.ArgumentList.Add(path);
                process.StartInfo.ArgumentList.Add("-");
                Assert.True(process.Start());
                var textTask=process.StandardOutput.ReadToEndAsync();
                var error=process.StandardError.ReadToEndAsync();
                using(var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    try{await process.WaitForExitAsync(budget.Token);}
                    catch(OperationCanceledException){process.Kill(true);throw;}
                }
                Assert.True(process.ExitCode==0,await error);
                var text=await textTask;
                var after=-1;
                for(var i=1;i<=17;i++)
                {
                    var marker="CHUNKROW"+i.ToString("D3");
                    var pos=text.IndexOf(marker,StringComparison.Ordinal);
                    Assert.True(pos>after);
                    Assert.Equal(pos,text.LastIndexOf(marker,StringComparison.Ordinal));
                    after=pos;
                }
                Assert.Contains("س",text);Assert.Contains("ل",text);Assert.Contains("م",text);
                Assert.Empty(Directory.GetDirectories(root));
                File.Delete(path);
                config["ReportExport:Jobs:StreamingPdf:MaxPartBytes"]="5";
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>assembly.Render(snapshot,failed,renderer.RenderAsync));
                Assert.Empty(Directory.GetDirectories(root));
                config["ReportExport:Jobs:StreamingPdf:MaxPartBytes"]=null;
                config["ReportExport:Jobs:StreamingPdf:MaxPages"]="1";
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>assembly.Render(snapshot,failed,renderer.RenderAsync));
                Assert.Empty(Directory.GetDirectories(root));
                config["ReportExport:Jobs:StreamingPdf:MaxPages"]=null;
                using var cancel=new CancellationTokenSource();
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>assembly.Render(snapshot,failed,async(doc,ct)=>{
                        var pdf=await renderer.RenderAsync(doc,ct);cancel.Cancel();return pdf;
                    },cancel.Token));
                Assert.Empty(Directory.GetDirectories(root));
                Assert.Equal(17L,await rows.Replay((row,ct)=>ValueTask.CompletedTask));
                // Exercise the real complete visual PDF path, including a standalone
                // signature page and chart generated from the same full spool.
                config["Report:EnableIndependentVisualLayout"]="true";
                config["Report:EnableIndependentPivotPreview"]="true";
                var measure=Guid.NewGuid();
                var pivot=new ReportAdvancedPivotDefinition(2,id,new[]{TableLayoutField.From(cols[0])},new[]{TableLayoutField.From(cols[1])},
                    new[]{new ReportPivotMeasure(measure,"تعداد","countRows")});
                var flow=new IndependentVisualLayout(1,new IndependentVisualBlock[]{
                    new(Guid.NewGuid(),"text",Text:"VISUALBEGIN",TextStyle:"title",Alignment:"center"),
                    new(Guid.NewGuid(),"table",id),
                    new(Guid.NewGuid(),"pivotChart",id,MeasureGuid:measure,ChartMode:"grouped"),
                    new(Guid.NewGuid(),"pageBreak"),
                    new(Guid.NewGuid(),"signature",Text:"VISUALFINISH",TextStyle:"body",Alignment:"end")});
                var visualReport=snapshot.Report with{Layout=snapshot.Report.Layout! with{VisualLayout=flow,Pivots=new[]{pivot}}};
                await using var visualRows=await storage.Capture(2,rows.Replay);
                await using var visualSnapshot=new IndependentSpooledReport(visualReport,
                    new[]{new IndependentSpooledDataset(new(id,"مجموعه",cols),visualRows)});
                var visualPath=Path.Combine(root,"visual.pdf");
                await using(var visualOutput=new FileStream(visualPath,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None))
                    await assembly.Render(visualSnapshot,visualOutput,renderer.RenderAsync);
                using var visualTextProcess=new Process{StartInfo=new ProcessStartInfo{
                    FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                    RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8}};
                visualTextProcess.StartInfo.ArgumentList.Add("-layout");
                visualTextProcess.StartInfo.ArgumentList.Add(visualPath);
                visualTextProcess.StartInfo.ArgumentList.Add("-");
                Assert.True(visualTextProcess.Start());
                var visualTextTask=visualTextProcess.StandardOutput.ReadToEndAsync();
                var visualError=visualTextProcess.StandardError.ReadToEndAsync();
                using(var visualBudget=new CancellationTokenSource(TimeSpan.FromSeconds(30)))
                {
                    try{await visualTextProcess.WaitForExitAsync(visualBudget.Token);}
                    catch(OperationCanceledException){visualTextProcess.Kill(true);throw;}
                }
                Assert.True(visualTextProcess.ExitCode==0,await visualError);
                var visualText=await visualTextTask;
                var firstVisual=visualText.IndexOf("VISUALBEGIN",StringComparison.Ordinal);
                var lastRow=visualText.IndexOf("CHUNKROW017",StringComparison.Ordinal);
                var lastVisual=visualText.IndexOf("VISUALFINISH",StringComparison.Ordinal);
                Assert.True(firstVisual>=0&&lastRow>firstVisual&&lastVisual>lastRow);
                for(var i=1;i<=17;i++)Assert.Contains("CHUNKROW"+i.ToString("D3"),visualText);
                Assert.True(await checker.Pages(visualPath)>=2);
                File.Delete(visualPath);
                Assert.Empty(Directory.GetDirectories(root));

            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task StreamingPdfAssemblyFailsClosedBeforeInvokingRendererWhenDisabled()
    {
        var config=Config();
        var storage=new IndependentExportRowSpoolStorage(config);
        var chunks=new IndependentStreamingPdfChunks(new IndependentExternalGroupEvaluator(
            new IndependentExportExternalSort(storage,config),config),config);
        var assembly=new IndependentStreamingPdf(chunks,config);
        using var output=new MemoryStream();
        await Assert.ThrowsAsync<ServiceExeption>(()=>assembly.Render(null!,output,(doc,ct)=>throw new InvalidOperationException()));
        Assert.Equal(0L,output.Length);
    }


    [Fact]
    public async Task ProvisionedBrowserPrintsSavedPivotBandsWithSearchableExactTotals()
    {
        var executable=Environment.GetEnvironmentVariable("REPORT_PDF_CHROMIUM");
        if(string.IsNullOrWhiteSpace(executable))
        {
            Assert.NotEqual("true",Environment.GetEnvironmentVariable("REPORT_PDF_REQUIRE_LIVE"));
            return;
        }
        await using var renderer=new ChromiumReportPdfRenderer(Config(
            ("ReportExport:Pdf:Enabled","true"),("ReportExport:Pdf:ExecutablePath",executable),
            ("ReportExport:Pdf:ChromiumSandbox",Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true")));
        var saved=IndependentPivotPdfTests.Saved(Enumerable.Range(0,104)
            .Select(i=>new[]{"سلام","R1","P"+(i%4),"K","12.34"}).ToArray());
        var settings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait"};
        var doc=IndependentPivotPdf.Build(saved,settings);
        Assert.True(doc.Datasets.Count>1);
        var bytes=await renderer.RenderAsync(doc);
        Assert.Equal("%PDF-",Encoding.ASCII.GetString(bytes,0,5));
        var dir=Directory.CreateTempSubdirectory("pivot-pdf-").FullName;
        try
        {
            var path=Path.Combine(dir,"pivot.pdf");
            await File.WriteAllBytesAsync(path,bytes);
            using var process=new Process{StartInfo=new ProcessStartInfo{
                FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                RedirectStandardError=true,StandardOutputEncoding=Encoding.UTF8}};
            process.StartInfo.ArgumentList.Add("-layout");
            process.StartInfo.ArgumentList.Add(path);
            process.StartInfo.ArgumentList.Add("-");
            Assert.True(process.Start());
            var output=process.StandardOutput.ReadToEndAsync();
            var error=process.StandardError.ReadToEndAsync();
            using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(30));
            try{await process.WaitForExitAsync(budget.Token);}
            catch(OperationCanceledException){process.Kill(true);throw;}
            Assert.True(process.ExitCode==0,await error);
            var text=await output;
            for(var i=0;i<4;i++)Assert.Contains("P"+i,text);
            Assert.Contains("R1",text);
            Assert.Contains("104",text);
            Assert.Contains("1283.36",text);
            Assert.Contains("12.34",text);
            Assert.Contains("س",text);Assert.Contains("ل",text);Assert.Contains("م",text);
            Assert.True(text.Count(c=>c=='\f')>=doc.Datasets.Count);
        }
        finally{Directory.Delete(dir,true);}
    }
}
