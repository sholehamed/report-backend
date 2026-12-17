using System.IO.Compression;
using System.Xml.Linq;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentVisualTabularExportTests
{
    private static readonly XNamespace Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    [Fact]
    public async Task VisualExportsFollowSavedFlowUseCompleteRowsAndExactPivotWithoutExposingOmittedData()
    {
        var root=Directory.CreateTempSubdirectory("report-visual-tabular-").FullName;
        try
        {
            var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
                ["ReportExport:Jobs:Spool:Enabled"]="true",
                ["ReportExport:Jobs:Spool:Root"]=root,
                ["ReportExport:Jobs:StreamingCsv:Enabled"]="true",
                ["ReportExport:Jobs:StreamingExcel:Enabled"]="true",
                ["Report:EnableIndependentVisualLayout"]="true",
                ["Report:EnableIndependentPivotPreview"]="true",
                ["Report:EnableIndependentLayoutExpressions"]="true"
            }).Build();
            var storage=new IndependentExportRowSpoolStorage(config);
            var groups=new IndependentExternalGroupEvaluator(new IndependentExportExternalSort(storage,config),config);
            var csv=new IndependentStreamingCsvArchive(groups,config);
            var excel=new IndependentStreamingExcel(groups,config);
            var id=Guid.NewGuid();var measure=Guid.NewGuid();var secondId=Guid.NewGuid();
            var fields=new[]{new CustomQueryVerifiedColumn(1,"گروه",231,"nvarchar",100,0,0,true),
                new CustomQueryVerifiedColumn(2,"ستون",231,"nvarchar",100,0,0,true)};
            var pivot=new ReportAdvancedPivotDefinition(2,id,new[]{TableLayoutField.From(fields[0])},new[]{TableLayoutField.From(fields[1])},
                new[]{new ReportPivotMeasure(measure,"تعداد","countRows")});
            var expression=new LayoutExpressionProgram(1,id,"row",Array.Empty<LayoutExpressionBinding>(),
                new[]{new LayoutExpressionDefinition(Guid.NewGuid(),"نتیجه","number",new("literal",LiteralType:"number",Literal:"104"))});
            var formula=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),"محاسبات","row",
                IndependentExpressionExportPresentation.Columns(expression)) with{SourceDatasetGuid=id,ExpressionScope="row"};
            var blocks=new IndependentVisualBlock[]{
                new(Guid.NewGuid(),"text",Text:"=VISUAL-START",TextStyle:"title",Alignment:"center"),
                new(Guid.NewGuid(),"pivotChart",id,MeasureGuid:measure,ChartMode:"stacked"),
                new(Guid.NewGuid(),"table",id),
                new(Guid.NewGuid(),"rowExpressions",id),
                new(Guid.NewGuid(),"pivot",id),
                new(Guid.NewGuid(),"table",id),
                new(Guid.NewGuid(),"pageBreak"),
                new(Guid.NewGuid(),"table",secondId),
                new(Guid.NewGuid(),"signature",Text:"VISUAL-END",TextStyle:"body",Alignment:"end")
            };
            var layout=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>()){
                VisualLayout=new(1,blocks),Pivots=new[]{pivot},Expressions=new[]{expression}};
            await using var main=await storage.Capture(2,async(sink,ct)=>{
                for(var i=0;i<104;i++)await sink(new[]{i%2==0?"A":"B","X"},ct);
                return 104;
            });
            await using var calculations=await storage.Capture(1,async(sink,ct)=>{
                for(var i=0;i<104;i++)await sink(new[]{"104"},ct);return 104;
            });
            var secondFields=new[]{new CustomQueryVerifiedColumn(1,"اندازه",231,"nvarchar",100,0,0,true)};
            await using var second=await storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"SECOND-1"},ct);await sink(new[]{"SECOND-2"},ct);return 2;
            });
            await using var omitted=await storage.Capture(2,async(sink,ct)=>{
                await sink(new[]{"UNREFERENCED","DATA"},ct);return 1;
            });
            await using var snapshot=new IndependentSpooledReport(new(Guid.NewGuid(),"گزارش",Guid.NewGuid(),layout),
                new IndependentSpooledDataset[]{new(new(id,"TABLE",fields),main),new(formula,calculations),
                    new(new(Guid.NewGuid(),"UNREFERENCED",fields),omitted), new(new(secondId,"SECOND",secondFields),second)});
            using(var output=new MemoryStream())
            {
                await csv.Render(snapshot,output);
                using var zip=new ZipArchive(output,ZipArchiveMode.Read,true);
                string File(string name){using var reader=new StreamReader(zip.GetEntry(name)!.Open());return reader.ReadToEnd();}
                Assert.Equal(10,zip.Entries.Count);
                Assert.Contains("'=VISUAL-START",File("block-001.csv"));
                Assert.Contains("\"A\",\"52\"",File("block-002.csv"));
                Assert.Contains("\"B\",\"52\"",File("block-002.csv"));
                Assert.Equal(105,File("block-003.csv").Split("\r\n",StringSplitOptions.RemoveEmptyEntries).Length);
                Assert.Equal(105,File("block-004.csv").Split("\r\n",StringSplitOptions.RemoveEmptyEntries).Length);
                Assert.Contains("\"104\",\"104\"",File("block-005.csv"));
                Assert.Equal(File("block-003.csv"),File("block-006.csv"));
                Assert.Equal(new[]{"\"اندازه\"","\"SECOND-1\"","\"SECOND-2\""},
                    File("block-008.csv").Split("\r\n",StringSplitOptions.RemoveEmptyEntries));
                Assert.Contains("VISUAL-END",File("block-009.csv"));
                Assert.DoesNotContain("UNREFERENCED",string.Concat(zip.Entries.Select(e=>File(e.FullName))));
            }
            using(var output=new MemoryStream())
            {
                await excel.Render(snapshot,output);
                using var zip=new ZipArchive(output,ZipArchiveMode.Read,true);
                XDocument Part(string path){using var stream=zip.GetEntry(path)!.Open();return XDocument.Load(stream);}
                XDocument Sheet(int n)=>Part($"xl/worksheets/sheet{n}.xml");
                string? Value(XDocument sheet,string address)
                {
                    var c=sheet.Descendants(Ns+"c").Single(x=>(string?)x.Attribute("r")==address);
                    return c.Element(Ns+"v")?.Value??c.Element(Ns+"is")?.Element(Ns+"t")?.Value;
                }
                Assert.Equal(10,Part("xl/workbook.xml").Descendants(Ns+"sheet").Count());
                Assert.Equal("=VISUAL-START",Value(Sheet(2),"A2"));
                Assert.Empty(Sheet(2).Descendants(Ns+"f"));
                Assert.Equal("52",Value(Sheet(3),"B3"));Assert.Equal("52",Value(Sheet(3),"B4"));
                Assert.Equal(105,Sheet(4).Descendants(Ns+"row").Count());
                Assert.Equal("104",Value(Sheet(5),"A105"));
                Assert.Equal("104",Value(Sheet(6),"D5"));
                Assert.Contains(Sheet(6).Descendants(Ns+"mergeCell"),e=>(string?)e.Attribute("ref")=="A1:A2");
                Assert.Equal(105,Sheet(7).Descendants(Ns+"row").Count());
                Assert.Equal("اندازه",Value(Sheet(9),"A1"));
                Assert.Equal("SECOND-1",Value(Sheet(9),"A2"));
                Assert.Equal("SECOND-2",Value(Sheet(9),"A3"));
                Assert.Equal(3,Sheet(9).Descendants(Ns+"row").Count());
                Assert.Equal("VISUAL-END",Value(Sheet(10),"A2"));
                Assert.DoesNotContain("UNREFERENCED",string.Concat(Enumerable.Range(1,10).Select(n=>Sheet(n).ToString())));
            }
            config["Report:EnableIndependentPivotPreview"]="false";
            using(var output=new MemoryStream())await Assert.ThrowsAsync<ServiceExeption>(()=>csv.Render(snapshot,output));
            using(var output=new MemoryStream())await Assert.ThrowsAsync<ServiceExeption>(()=>excel.Render(snapshot,output));
            config["Report:EnableIndependentVisualLayout"]="false";
            using(var output=new MemoryStream())
            {
                await csv.Render(snapshot,output);
                using var zip=new ZipArchive(output,ZipArchiveMode.Read,true);
                Assert.NotNull(zip.GetEntry("dataset-003.csv"));Assert.Null(zip.GetEntry("block-001.csv"));
            }
            using(var output=new MemoryStream())
            {
                await excel.Render(snapshot,output);
                using var zip=new ZipArchive(output,ZipArchiveMode.Read,true);
                using var stream=zip.GetEntry("xl/workbook.xml")!.Open();
                Assert.Equal(5,XDocument.Load(stream).Descendants(Ns+"sheet").Count());
            }
        }
        finally{Directory.Delete(root,true);}
    }
}
