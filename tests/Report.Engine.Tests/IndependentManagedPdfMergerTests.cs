using Application.Common.Exceptions;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using PdfSharp.Pdf;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentManagedPdfMergerTests
{
    private static IConfiguration Config(string root)=>new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string,string?>{["ReportExport:Pdf:BundleRoot"]=root}).Build();

    [Fact]
    public async Task DirectPdfNeedsNoNativeToolsAndCountsAllPages()
    {
        var root=Directory.CreateTempSubdirectory("report-managed-pdf-").FullName;
        try
        {
            var config=Config(root);
            Assert.Throws<ServiceExeption>(()=>new IndependentPdfPageMerger(config));
            var merger=new IndependentPdfPageMerger(config,allowManagedFallback:true);
            var first=Path.Combine(root,"first.pdf");
            var second=Path.Combine(root,"second.pdf");
            var final=Path.Combine(root,"final.pdf");
            using(var doc=new PdfDocument()){doc.AddPage();doc.AddPage();doc.Save(first);}
            using(var doc=new PdfDocument()){doc.AddPage();doc.Save(second);}
            Assert.Equal(2,await merger.Pages(first));
            Assert.Equal(1,await merger.Pages(second));
            await merger.Merge(first,second,final);
            Assert.Equal(3,await merger.Pages(final));
            using var cancel=new CancellationTokenSource();
            cancel.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>merger.Pages(final,cancel.Token));
            await Assert.ThrowsAsync<ServiceExeption>(()=>merger.Merge(first,second,final));
            config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]="invalid";
            Assert.Throws<ServiceExeption>(()=>new IndependentPdfPageMerger(config,allowManagedFallback:true));
            config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]=null;
            File.WriteAllText(Path.Combine(root,ReportPdfToolsBundle.ManifestName),"{}");
            Assert.Throws<ServiceExeption>(()=>new IndependentPdfPageMerger(config,allowManagedFallback:true));
        }
        finally{Directory.Delete(root,true);}
    }
}
