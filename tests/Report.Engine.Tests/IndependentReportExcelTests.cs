using Microsoft.Extensions.Configuration;
using System.IO.Compression;
using System.Xml.Linq;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportExcelTests
{
    private static readonly XNamespace Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static CustomQueryVerifiedColumn Field(int ordinal,string label,int type=231)
        =>new(ordinal,label,type,type==231?"nvarchar":"decimal",100,28,2,true);
    private static IndependentExportSnapshot Snapshot(params IndependentExportDataset[] datasets)
        =>new(Guid.NewGuid(),"گزارش",Guid.NewGuid(),datasets);
    private static Dictionary<string,XDocument> Read(IndependentExportSnapshot snapshot)
    {
        using var buffer=new MemoryStream(IndependentReportExcel.Render(snapshot));
        using var zip=new ZipArchive(buffer,ZipArchiveMode.Read);
        return zip.Entries.ToDictionary(e=>e.FullName,e=>{
            using var stream=e.Open();return XDocument.Load(stream);
        });
    }
    private static XElement Cell(XDocument doc,string address)
        =>doc.Descendants(Ns+"c").Single(c=>(string?)c.Attribute("r")==address);
    private static string? Value(XDocument doc,string address)
        =>Cell(doc,address).Element(Ns+"v")?.Value??Cell(doc,address).Element(Ns+"is")?.Element(Ns+"t")?.Value;

    [Fact]
    public void WritesSeparateSheetsWithInlineTextAndExactNumericPolicy()
    {
        var cols=new[]{Field(1,"عنوان"),Field(2,"مقدار",106)};
        var rows=new string?[][]{new[]{"=1+1","12.34"},new[]{"00123","1234567890123456"},new[]{"_x0041_","-12.34"},
            new string?[]{null,null},new[]{"","0.1"}};
        var d=new IndependentExportDataset(Guid.NewGuid(),"../invalid",cols,rows,null,rows.Length);
        var files=Read(Snapshot(d,d with{DatasetGuid=Guid.NewGuid(),Label="مجموعه دوم"}));
        Assert.Equal(8,files.Count);
        Assert.Equal(3,files["xl/workbook.xml"].Descendants(Ns+"sheet").Count());
        var sheet=files["xl/worksheets/sheet2.xml"];
        Assert.Equal("1",(string?)sheet.Descendants(Ns+"sheetView").Single().Attribute("rightToLeft"));
        Assert.Equal("inlineStr",(string?)Cell(sheet,"A2").Attribute("t"));
        Assert.Equal("=1+1",Value(sheet,"A2"));Assert.Empty(sheet.Descendants(Ns+"f"));
        Assert.Equal("12.34",Cell(sheet,"B2").Element(Ns+"v")?.Value);
        Assert.Equal("00123",Value(sheet,"A3"));
        Assert.Equal("inlineStr",(string?)Cell(sheet,"B3").Attribute("t"));
        Assert.Equal("1234567890123456",Value(sheet,"B3"));
        Assert.Equal("_x005F_x0041_",Value(sheet,"A4"));
        Assert.Equal("-12.34",Cell(sheet,"B4").Element(Ns+"v")?.Value);
        Assert.Null(Value(sheet,"A5"));Assert.Equal("",Value(sheet,"A6"));
        Assert.Equal("../invalid",Value(files["xl/worksheets/sheet1.xml"],"B2"));
    }

    private static IndependentExportDataset Designed(string scope)
    {
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),new[]{Field(1,"متن"),Field(2,"عدد",106)});
        var cols=schema.Columns.Reverse().Select((c,i)=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(c),i==0?175:105,i==0?"end":"center")).ToArray();
        var leaves=cols.Select((c,i)=>new TableHeaderNode(Guid.NewGuid(),"برگ "+(i+1),c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray();
        var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,cols,
            new[]{new TableHeaderNode(Guid.NewGuid(),"سربرگ",null,leaves)},true);
        var header=ReportTableLayoutContract.Compile(table,schema);
        var grouping=scope=="group"?new TableGrouping(1,Guid.NewGuid(),new[]{cols[1].ColumnGuid}):null;
        var cell=new TableFooterCell(Guid.NewGuid(),cols[0].ColumnGuid,2,"aggregate",Operation:"countRows");
        var footer=new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,scope,grouping?.GroupingGuid,new[]{new TableFooterRow(new[]{cell})});
        var rows=Enumerable.Range(0,104).Select(_=>(IReadOnlyList<string?>)new string?[]{"12.34",null}).ToArray();
        var value=new TableFooterValue(cell.CellGuid,0,0,2,"aggregate",scope=="visibleRows"?"100":"104");
        var rendered=new IndependentRenderedTable(header,footer,grouping,
            grouping==null?new[]{value}:Array.Empty<TableFooterValue>(),
            grouping==null?Array.Empty<TableGroupSubtotal>():new[]{new TableGroupSubtotal(new string?[]{null},104,new[]{value})});
        return new(schema.DatasetGuid,"مجموعه",schema.Columns.Reverse().ToArray(),rows,rendered,100);
    }

    [Fact]
    public void PreservesMergedHeadersWidthsAlignmentPrintTitlesAndVisibleFooter()
    {
        var files=Read(Snapshot(Designed("visibleRows")));
        var sheet=files["xl/worksheets/sheet2.xml"];
        var merges=sheet.Descendants(Ns+"mergeCell").Select(c=>(string?)c.Attribute("ref")).ToArray();
        Assert.Contains("A1:B1",merges);Assert.Contains("A108:B108",merges);Assert.Contains("A109:B109",merges);
        Assert.Equal("سربرگ",Value(sheet,"A1"));Assert.Equal("برگ 1",Value(sheet,"A2"));
        Assert.Equal("12.34",Value(sheet,"A106"));Assert.Equal("3",(string?)Cell(sheet,"A3").Attribute("s"));
        Assert.Equal("2",(string?)Cell(sheet,"B3").Attribute("s"));
        Assert.Equal("24.29",(string?)sheet.Descendants(Ns+"col").First().Attribute("width"));
        Assert.Equal("2",(string?)sheet.Descendants(Ns+"pane").Single().Attribute("ySplit"));
        Assert.Contains("فقط نمونه پیش‌نمایش (نه کل خروجی)",Value(sheet,"A108")!);
        Assert.Equal("100",Value(sheet,"A109"));
        var print=files["xl/workbook.xml"].Descendants(Ns+"definedName").Single();
        Assert.Equal("'داده 01'!$1:$2",print.Value);Assert.Equal("1",(string?)print.Attribute("localSheetId"));
    }

    [Fact]
    public void PreservesServerGroupSummaryAndNullKey()
    {
        var sheet=Read(Snapshot(Designed("group")))["xl/worksheets/sheet2.xml"];
        Assert.Equal("گروه‌های کل داده مجاز",Value(sheet,"A108"));
        Assert.Equal("تعداد ردیف گروه: 104",Value(sheet,"A109"));
        Assert.Equal("برگ 2: NULL",Value(sheet,"A110"));
        Assert.Equal("104",Value(sheet,"A111"));
    }

    [Fact]
    public void RejectsInvalidRowsOversizedTextAndCancellation()
    {
        var d=Designed("group");
        Assert.Throws<ServiceExeption>(()=>IndependentReportExcel.Render(Snapshot(d with{
            Rows=new IReadOnlyList<string?>[]{new string?[]{"1"}},PreviewSampleRowCount=1})));
        Assert.Throws<ServiceExeption>(()=>IndependentReportExcel.Render(Snapshot(d with{
            Rows=new IReadOnlyList<string?>[]{new string?[]{"1",new string('x',32768)}},PreviewSampleRowCount=1})));
        using var ct=new CancellationTokenSource();ct.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentReportExcel.Render(Snapshot(d),ct.Token));
    }
    private static IConfigurationRoot StreamingConfig(string root)
        =>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Spool:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Root"]=root,
            ["ReportExport:Jobs:Spool:Sort:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="17",
            ["ReportExport:Jobs:StreamingExcel:Enabled"]="true"
        }).Build();

    private static Infrastructure.Services.IndependentStreamingExcel StreamingRenderer(
        Infrastructure.Services.IndependentExportRowSpoolStorage storage,IConfiguration config)
        =>new(new Infrastructure.Services.IndependentExternalGroupEvaluator(
            new Infrastructure.Services.IndependentExportExternalSort(storage,config),config),config);

    [Fact]
    public async Task StreamingExcelSplitsDataSheetsPreservesHeadersAndWritesCompleteSummary()
    {
        var root=Directory.CreateTempSubdirectory("report-streaming-xlsx-").FullName;
        try
        {
            var config=StreamingConfig(root);
            config["ReportExport:Jobs:StreamingExcel:MaxRowsPerSheet"]="10";
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var renderer=StreamingRenderer(storage,config);
            foreach(var scope in new[]{"visibleRows","dataset","group"})
            {
                var designed=Designed(scope);var t=designed.Table!;
                var expected=Snapshot(designed);
                await using var spool=await storage.Capture(2,async(sink,ct)=>{
                    foreach(var row in designed.Rows)await sink(row.Reverse().ToArray(),ct);
                    return designed.Rows.Count;
                });
                await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                    new IndependentStreamingReport(expected.ReportGuid,expected.Name,expected.RevisionGuid,
                        new IndependentLayoutDocument(1,new[]{new IndependentTableDesign(t.Header.Layout,t.Footer,t.Grouping)})),
                    new[]{new Infrastructure.Services.IndependentSpooledDataset(
                        new(designed.DatasetGuid,designed.Label,designed.Columns.OrderBy(c=>c.Ordinal).ToArray()),spool)});
                using var buffer=new MemoryStream();
                await renderer.Render(snapshot,buffer);
                Assert.Equal(0L,buffer.Position);
                using var zip=new ZipArchive(buffer,ZipArchiveMode.Read,true);
                XDocument Part(string path)
                {using var stream=zip.GetEntry(path)!.Open();return XDocument.Load(stream);}
                var workbook=Part("xl/workbook.xml");
                Assert.Equal(15,workbook.Descendants(Ns+"sheet").Count());
                Assert.Equal(14,workbook.Descendants(Ns+"definedName").Count());
                for(var s=2;s<=14;s++)
                {
                    var sheet=Part($"xl/worksheets/sheet{s}.xml");
                    Assert.Equal(10,sheet.Descendants(Ns+"row").Count());
                    Assert.Equal("1",(string?)sheet.Descendants(Ns+"sheetView").Single().Attribute("rightToLeft"));
                    Assert.Equal("2",(string?)sheet.Descendants(Ns+"pane").Single().Attribute("ySplit"));
                    Assert.Equal("A1:B1",(string?)sheet.Descendants(Ns+"mergeCell").Single().Attribute("ref"));
                    Assert.Equal("سربرگ",Value(sheet,"A1"));
                    Assert.Equal("12.34",Value(sheet,"A10"));
                    Assert.Equal("3",(string?)Cell(sheet,"A3").Attribute("s"));
                    Assert.Equal("2",(string?)Cell(sheet,"B3").Attribute("s"));
                    Assert.Null(Value(sheet,"B3"));
                }
                var summary=Part("xl/worksheets/sheet15.xml");
                Assert.Equal(2,summary.Descendants(Ns+"row").Count());
                if(scope=="group")
                {
                    Assert.Null(summary.Descendants(Ns+"f").FirstOrDefault());
                    Assert.Equal("NULL",Value(summary,"B2"));
                    Assert.Equal("104",Value(summary,"C2"));
                    Assert.Equal("104",Value(summary,"E2"));
                }
                else
                {
                    Assert.Equal(scope=="dataset"?"104":"100",Value(summary,"B2"));
                    Assert.Equal(scope=="dataset"?"104":"100",Value(summary,"D2"));
                }
                var index=Part("xl/worksheets/sheet1.xml");
                Assert.Equal(15,index.Descendants(Ns+"row").Count());
                Assert.Equal("8",Value(index,"E2"));
                Assert.Equal("100",Value(index,"F2"));
                Assert.Equal("خلاصه",Value(index,"D15"));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task DirectQueryExcelHasOnlyTheDataSheetAndAll45000Rows()
    {
        var root=Directory.CreateTempSubdirectory("report-query-xlsx-").FullName;
        try
        {
            var config=StreamingConfig(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var renderer=new Infrastructure.Services.IndependentStreamingExcel(new Infrastructure.Services.IndependentExternalGroupEvaluator(
                new Infrastructure.Services.IndependentExportExternalSort(storage,config),config),config,includeIndex:false);
            var cols=new[]{Field(1,"عنوان"),Field(2,"مقدار",106)};
            await using var spool=await storage.Capture(2,async(sink,ct)=>{
                for(var i=1;i<=45000;i++)await sink(new[]{"ردیف "+i,i.ToString(System.Globalization.CultureInfo.InvariantCulture)},ct);
                return 45000;
            });
            await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",null,null),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(new(Guid.NewGuid(),"مجموعه",cols),spool)});
            using var buffer=new MemoryStream();
            await renderer.Render(snapshot,buffer);
            using var zip=new ZipArchive(buffer,ZipArchiveMode.Read,true);
            using(var workbook=zip.GetEntry("xl/workbook.xml")!.Open())
            {
                var sheet=Assert.Single(XDocument.Load(workbook).Descendants(Ns+"sheet"));
                Assert.Equal("گزارش",(string?)sheet.Attribute("name"));
                Assert.Equal("1",(string?)sheet.Attribute("sheetId"));
            }
            Assert.Null(zip.GetEntry("xl/worksheets/sheet2.xml"));
            using var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
            using var reader=System.Xml.XmlReader.Create(stream);
            int rows=0;
            while(reader.Read())
            {
                if(reader.NodeType!=System.Xml.XmlNodeType.Element||reader.LocalName!="row")continue;
                rows++;
                if(rows==45001)
                {
                    using var subtree=reader.ReadSubtree();
                    var row=XElement.Load(subtree);
                    Assert.Equal("45000",row.Elements(Ns+"c").Last().Element(Ns+"v")?.Value);
                }
            }
            Assert.Equal(45001,rows);
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task StreamingExcelWritesLargePrivateFileAndKeepsExactTextAndNumericPolicy()
    {
        var root=Directory.CreateTempSubdirectory("report-large-xlsx-").FullName;
        try
        {
            var config=StreamingConfig(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var renderer=StreamingRenderer(storage,config);
            var cols=new[]{Field(1,"عنوان"),Field(2,"مقدار",106)};
            await using(var spool=await storage.Capture(2,async(sink,ct)=>{
                for(var i=1;i<=100000;i++)
                    await sink(new[]{i==1?"=1+1":i==2?"_x0041_":"سلام",i==2?"1234567890123456":"12.34"},ct);
                return 100000;
            }))
            await using(var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",null,null),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(new(Guid.NewGuid(),"مجموعه",cols),spool)}))
            {
                await using(var file=new FileStream(Path.Combine(root,"fixture.xlsx"),FileMode.CreateNew,
                    FileAccess.ReadWrite,FileShare.None,65536,FileOptions.Asynchronous|FileOptions.DeleteOnClose))
                {
                    await renderer.Render(snapshot,file);
                    using var zip=new ZipArchive(file,ZipArchiveMode.Read,true);
                    using var stream=zip.GetEntry("xl/worksheets/sheet2.xml")!.Open();
                    using var reader=System.Xml.XmlReader.Create(stream);
                    int rows=0;
                    while(reader.Read())
                    {
                        if(reader.NodeType!=System.Xml.XmlNodeType.Element)continue;
                        Assert.NotEqual("f",reader.LocalName);
                        if(reader.LocalName!="row")continue;
                        rows++;
                        if(rows is 2 or 3)
                        {
                            using var subtree=reader.ReadSubtree();
                            var r=XElement.Load(subtree);
                            var cells=r.Elements(Ns+"c").ToArray();
                            Assert.Equal("inlineStr",(string?)cells[0].Attribute("t"));
                            Assert.Equal(rows==2?"=1+1":"_x005F_x0041_",cells[0].Descendants(Ns+"t").Single().Value);
                            if(rows==2)Assert.Equal("12.34",cells[1].Element(Ns+"v")?.Value);
                            else
                            {
                                Assert.Equal("inlineStr",(string?)cells[1].Attribute("t"));
                                Assert.Equal("1234567890123456",cells[1].Descendants(Ns+"t").Single().Value);
                            }
                        }
                    }
                    Assert.Equal(100001,rows);
                }
                config["ReportExport:Jobs:StreamingExcel:MaxUncompressedBytes"]="128";
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>renderer.Render(snapshot,failed));
                config["ReportExport:Jobs:StreamingExcel:MaxUncompressedBytes"]=null;
                config["ReportExport:Jobs:StreamingExcel:MaxRowsPerSheet"]="10";
                config["ReportExport:Jobs:StreamingExcel:MaxSheets"]="2";
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>renderer.Render(snapshot,failed));
                config["ReportExport:Jobs:StreamingExcel:Enabled"]="false";
                using(var disabled=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>renderer.Render(snapshot,disabled));
                config["ReportExport:Jobs:StreamingExcel:Enabled"]="true";
                using var cancel=new CancellationTokenSource();cancel.Cancel();
                using(var cancelled=new MemoryStream())
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>renderer.Render(snapshot,cancelled,cancel.Token));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

}
