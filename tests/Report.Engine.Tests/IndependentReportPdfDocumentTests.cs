using Microsoft.Extensions.Configuration;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportPdfDocumentTests
{
    private static CustomQueryVerifiedColumn Field(int ordinal,string label)
        =>new(ordinal,label,231,"nvarchar",100,0,0,true);
    private static IndependentExportSnapshot Snapshot(params IndependentExportDataset[] datasets)
        =>new(Guid.NewGuid(),"گزارش",Guid.NewGuid(),datasets);
    private static IndependentExportDataset Designed(string scope,bool empty=false)
    {
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),new[]{Field(1,"یک"),Field(2,"دو")});
        var cols=schema.Columns.Reverse().Select((c,i)=>new TableLayoutColumn(Guid.NewGuid(),
            TableLayoutField.From(c),i==0?175:105,i==0?"end":"center")).ToArray();
        var leaves=cols.Select((c,i)=>new TableHeaderNode(Guid.NewGuid(),"برگ "+(i+1),c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray();
        var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,cols,
            new[]{new TableHeaderNode(Guid.NewGuid(),"سربرگ",null,leaves)},false);
        var header=ReportTableLayoutContract.Compile(table,schema);
        var grouping=scope=="group"?new TableGrouping(1,Guid.NewGuid(),new[]{cols[1].ColumnGuid}):null;
        var cell=new TableFooterCell(Guid.NewGuid(),cols[0].ColumnGuid,2,"aggregate",Operation:"countRows");
        var footer=new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,scope,grouping?.GroupingGuid,new[]{new TableFooterRow(new[]{cell})});
        var rows=Enumerable.Range(0,empty?0:104).Select(_=>(IReadOnlyList<string?>)new string?[]{"12.34",null}).ToArray();
        var value=new TableFooterValue(cell.CellGuid,0,0,2,"aggregate",empty?"0":scope=="visibleRows"?"100":"104");
        var rendered=new IndependentRenderedTable(header,footer,grouping,
            grouping==null?new[]{value}:Array.Empty<TableFooterValue>(),
            grouping==null||empty?Array.Empty<TableGroupSubtotal>():new[]{new TableGroupSubtotal(new string?[]{null},104,new[]{value})});
        return new(schema.DatasetGuid,"مجموعه",schema.Columns.Reverse().ToArray(),rows,rendered,Math.Min(100,rows.Length));
    }

    [Fact]
    public void ProjectsCompleteRowsAndSavedGeometryWithoutInternalIdentifiers()
    {
        var snapshot=Snapshot(Designed("dataset"));
        var doc=IndependentReportPdfDocument.Build(snapshot);
        var d=Assert.Single(doc.Datasets);
        Assert.Equal("گزارش",doc.Title);
        Assert.Equal(104,d.Rows.Count);Assert.Equal(100,d.PreviewSampleRowCount);
        Assert.Equal(new string?[]{"12.34",null},d.Rows[^1]);
        Assert.Equal(2,d.HeaderRows);Assert.False(d.RepeatHeader);
        Assert.Equal(new IndependentPdfColumn(175,"end"),d.Columns[0]);
        Assert.Equal(new IndependentPdfCell(0,0,1,2,"سربرگ"),d.Headers.Single(c=>c.Row==0));
        Assert.Equal("dataset",d.Footer!.Scope);
        Assert.Equal(104,Assert.Single(d.Footer.Summaries).RowCount);
        Assert.Equal("104",Assert.Single(d.Footer.Summaries[0].Cells).Text);
        var json=JsonSerializer.Serialize(doc,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.DoesNotContain("datasetGuid",json);Assert.DoesNotContain("sqlType",json);
        Assert.DoesNotContain("reportGuid",json);Assert.DoesNotContain("revisionGuid",json);
        Assert.DoesNotContain(snapshot.ReportGuid.ToString(),json);
    }

    [Fact]
    public void CarriesPinnedPrintSettingsWithoutChangingDatasetValues()
    {
        var settings=IndependentPrintSettingsContract.Default with{
            Paper="A3",Orientation="portrait",BodySizePt=12,Font=new("vazirmatn",new string('a',64))
        };
        var snapshot=Snapshot(Designed("dataset")) with{PrintSettings=settings};
        var document=IndependentReportPdfDocument.Build(snapshot);
        Assert.Equal(settings,document.PrintSettings);
        Assert.Equal(104,Assert.Single(document.Datasets).Rows.Count);
        Assert.Throws<ServiceExeption>(()=>IndependentReportPdfDocument.Build(snapshot with{
            PrintSettings=settings with{BodySizePt=0}
        }));
        Assert.Null(IndependentReportPdfDocument.Build(snapshot with{PrintSettings=null}).PrintSettings);
    }

    [Fact]
    public void RetainsVisibleRowsScopeRatherThanTreatingItAsFullTotal()
    {
        var d=Assert.Single(IndependentReportPdfDocument.Build(Snapshot(Designed("visibleRows"))).Datasets);
        Assert.Equal(104,d.Rows.Count);
        Assert.Equal("visibleRows",d.Footer!.Scope);
        var summary=Assert.Single(d.Footer.Summaries);
        Assert.Equal(100,summary.RowCount);Assert.Empty(summary.Keys);
        Assert.Equal(new IndependentPdfCell(0,0,1,2,"100"),Assert.Single(summary.Cells));
    }

    [Fact]
    public void ProjectsGroupKeysIncludingNullAndEmptyGroups()
    {
        var doc=IndependentReportPdfDocument.Build(Snapshot(Designed("group"),Designed("group",true)));
        var summary=Assert.Single(doc.Datasets[0].Footer!.Summaries);
        Assert.Equal(104,summary.RowCount);
        Assert.Equal(new IndependentPdfKey("برگ 2",null),Assert.Single(summary.Keys));
        Assert.Equal("104",Assert.Single(summary.Cells).Text);
        Assert.Empty(doc.Datasets[1].Rows);Assert.Empty(doc.Datasets[1].Footer!.Summaries);
    }

    [Fact]
    public void HandlesUnconfiguredDatasetsAndRejectsIncompleteGridOrGroupCounts()
    {
        var d=Designed("group");
        var plain=Assert.Single(IndependentReportPdfDocument.Build(Snapshot(d with{Table=null})).Datasets);
        Assert.True(plain.RepeatHeader);Assert.Equal(1,plain.HeaderRows);Assert.Null(plain.Footer);
        Assert.Equal(new[]{"دو","یک"},plain.Headers.Select(c=>c.Text));
        Assert.Throws<ServiceExeption>(()=>IndependentReportPdfDocument.Build(Snapshot(d with{
            Table=d.Table! with{Header=d.Table.Header with{HeaderCells=Array.Empty<TableHeaderCell>()}}
        })));
        Assert.Throws<ServiceExeption>(()=>IndependentReportPdfDocument.Build(Snapshot(d with{
            Table=d.Table! with{Groups=new[]{d.Table.Groups[0] with{RowCount=103}}}
        })));
        Assert.Throws<ServiceExeption>(()=>IndependentReportPdfDocument.Build(Snapshot(d with{
            Rows=new IReadOnlyList<string?>[]{new string?[]{"invalid"}},PreviewSampleRowCount=1
        })));
        using var ct=new CancellationTokenSource();ct.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentReportPdfDocument.Build(Snapshot(d),ct.Token));
    }
    private static IConfigurationRoot ChunkConfig(string root)
        =>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Spool:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Root"]=root,
            ["ReportExport:Jobs:Spool:Sort:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="17",
            ["ReportExport:Jobs:StreamingPdf:Enabled"]="true",
            ["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]="30"
        }).Build();

    private static Infrastructure.Services.IndependentStreamingPdfChunks ChunkProducer(
        Infrastructure.Services.IndependentExportRowSpoolStorage storage,IConfiguration config)
        =>new(new Infrastructure.Services.IndependentExternalGroupEvaluator(
            new Infrastructure.Services.IndependentExportExternalSort(storage,config),config),config);

    [Fact]
    public async Task StreamingChunksKeepProjectionRangesAndWholeDatasetSummaryScopes()
    {
        var root=Directory.CreateTempSubdirectory("report-pdf-chunks-").FullName;
        try
        {
            var config=ChunkConfig(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var producer=ChunkProducer(storage,config);
            foreach(var scope in new[]{"dataset","visibleRows","group"})
            {
                var designed=Designed(scope);var t=designed.Table!;
                var expected=IndependentReportPdfDocument.Build(Snapshot(designed)).Datasets[0];
                var settings=IndependentPrintSettingsContract.Default with{Paper="A3",Orientation="portrait"};
                await using var spool=await storage.Capture(2,async(sink,ct)=>{
                    foreach(var row in designed.Rows)await sink(row.Reverse().ToArray(),ct);
                    return designed.Rows.Count;
                });
                await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                    new IndependentStreamingReport(Guid.NewGuid(),"گزارش",Guid.NewGuid(),
                        new IndependentLayoutDocument(1,new[]{new IndependentTableDesign(t.Header.Layout,t.Footer,t.Grouping)})
                        {PrintSettings=settings}),
                    new[]{new Infrastructure.Services.IndependentSpooledDataset(
                        new(designed.DatasetGuid,designed.Label,designed.Columns.OrderBy(c=>c.Ordinal).ToArray()),spool)});
                var docs=new List<IndependentPdfDocument>();
                Assert.Equal(5L,await producer.Produce(snapshot,(doc,ct)=>{docs.Add(doc);return ValueTask.CompletedTask;}));
                Assert.All(docs,doc=>Assert.Equal(settings,doc.PrintSettings));
                var datasets=docs.Select(doc=>Assert.Single(doc.Datasets)).ToArray();
                Assert.Equal(new[]{30,30,30,14,0},datasets.Select(d=>d.Rows.Count));
                long first=1;
                foreach(var d in datasets.Take(4))
                {
                    Assert.Equal(new IndependentPdfChunkInfo(104,first,first+d.Rows.Count-1,false),d.Chunk);
                    Assert.Equal(expected.Headers.ToArray(),d.Headers.ToArray());
                    Assert.Equal(expected.Columns.ToArray(),d.Columns.ToArray());
                    Assert.Null(d.Footer);Assert.False(d.RepeatHeader);
                    foreach(var row in d.Rows)Assert.Equal(new string?[]{"12.34",null},row.ToArray());
                    first+=d.Rows.Count;
                }
                var summary=datasets[4];
                Assert.Equal(new IndependentPdfChunkInfo(104,0,0,true),summary.Chunk);
                Assert.Equal(scope,summary.Footer!.Scope);
                var actual=Assert.Single(summary.Footer.Summaries);
                var baseline=Assert.Single(expected.Footer!.Summaries);
                Assert.Equal(baseline.RowCount,actual.RowCount);
                Assert.Equal(baseline.Cells.ToArray(),actual.Cells.ToArray());
                Assert.Equal(baseline.Keys.ToArray(),actual.Keys.ToArray());
                using var writer=new StringWriter();
                IndependentReportPrintHtml.Write(docs[4],writer);
                Assert.Contains("تعداد ردیف خروجی: 104",writer.ToString());
                Assert.Contains("خلاصه محاسبات",writer.ToString());
                Assert.DoesNotContain("هیچ رکوردی مطابق فیلترها یافت نشد",writer.ToString());
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task StreamingChunksHandleLargeSpoolsAndDenyResourceOverflow()
    {
        var root=Directory.CreateTempSubdirectory("report-pdf-large-chunks-").FullName;
        try
        {
            var config=ChunkConfig(root);
            config["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]="200";
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var producer=ChunkProducer(storage,config);
            var cols=new[]{Field(1,"عنوان"),Field(2,"مقدار")};
            await using(var spool=await storage.Capture(2,async(sink,ct)=>{
                for(var i=1;i<=100000;i++)
                    await sink(new[]{i.ToString(System.Globalization.CultureInfo.InvariantCulture),"سلام"},ct);
                return 100000;
            }))
            await using(var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",null,null),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(new(Guid.NewGuid(),"مجموعه",cols),spool)}))
            {
                long seen=0;
                Assert.Equal(500L,await producer.Produce(snapshot,(doc,ct)=>{
                    var d=Assert.Single(doc.Datasets);
                    Assert.Equal(200,d.Rows.Count);
                    Assert.Equal(new IndependentPdfChunkInfo(100000,seen+1,seen+200,false),d.Chunk);
                    foreach(var row in d.Rows)
                    {
                        seen++;
                        Assert.Equal(seen.ToString(System.Globalization.CultureInfo.InvariantCulture),row[0]);
                        Assert.Equal("سلام",row[1]);
                    }
                    return ValueTask.CompletedTask;
                }));
                Assert.Equal(100000L,seen);
                config["ReportExport:Jobs:StreamingPdf:MaxChunks"]="1";
                await Assert.ThrowsAsync<ServiceExeption>(()=>producer.Produce(snapshot,(doc,ct)=>ValueTask.CompletedTask));
                config["ReportExport:Jobs:StreamingPdf:MaxChunks"]=null;
                config["ReportExport:Jobs:StreamingPdf:Enabled"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>producer.Produce(snapshot,(doc,ct)=>ValueTask.CompletedTask));
                config["ReportExport:Jobs:StreamingPdf:Enabled"]="true";
                using var cancel=new CancellationTokenSource();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>producer.Produce(snapshot,(doc,ct)=>{
                    cancel.Cancel();return ValueTask.CompletedTask;
                },cancel.Token));
                Assert.Equal(100000L,await spool.Replay((row,ct)=>ValueTask.CompletedTask));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task StreamingChunksBoundSerializedPayloadAndSplitGroupSummaries()
    {
        var root=Directory.CreateTempSubdirectory("report-pdf-chunk-budget-").FullName;
        try
        {
            var config=ChunkConfig(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var producer=ChunkProducer(storage,config);
            var designed=Designed("group");var t=designed.Table!;
            var text=new string('آ',500);
            await using var spool=await storage.Capture(2,async(sink,ct)=>{
                for(var i=0;i<5;i++)await sink(new[]{i.ToString(),"12.34"},ct);
                return 5;
            });
            await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",Guid.NewGuid(),
                    new IndependentLayoutDocument(1,new[]{new IndependentTableDesign(t.Header.Layout,t.Footer,t.Grouping)})),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(
                    new(designed.DatasetGuid,designed.Label,designed.Columns.OrderBy(c=>c.Ordinal).ToArray()),spool)});
            config["ReportExport:Jobs:StreamingPdf:MaxSummariesPerChunk"]="2";
            var groupCounts=new List<int>();
            long covered=0;
            Assert.Equal(4L,await producer.Produce(snapshot,(doc,ct)=>{
                var d=Assert.Single(doc.Datasets);
                if(d.Chunk!.SummaryOnly)
                {
                    groupCounts.Add(d.Footer!.Summaries.Count);
                    covered+=d.Footer.Summaries.Sum(s=>s.RowCount);
                }
                return ValueTask.CompletedTask;
            }));
            Assert.Equal(new[]{2,2,1},groupCounts);Assert.Equal(5L,covered);
            await using var large=await storage.Capture(2,async(sink,ct)=>{
                for(var i=0;i<4;i++)await sink(new[]{text,"12.34"},ct);
                return 4;
            });
            await using var plain=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",null,null),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(
                    new(Guid.NewGuid(),"مجموعه",new[]{Field(1,"عنوان"),Field(2,"مقدار")}),large)});
            config["ReportExport:Jobs:StreamingPdf:MaxDocumentBytes"]="5000";
            Assert.Equal(4L,await producer.Produce(plain,(doc,ct)=>{
                Assert.Single(Assert.Single(doc.Datasets).Rows);
                Assert.True(JsonSerializer.SerializeToUtf8Bytes(doc,new JsonSerializerOptions(JsonSerializerDefaults.Web)).Length<=5000);
                return ValueTask.CompletedTask;
            }));
            config["ReportExport:Jobs:StreamingPdf:MaxDocumentBytes"]="1024";
            await Assert.ThrowsAsync<ServiceExeption>(()=>producer.Produce(plain,(doc,ct)=>ValueTask.CompletedTask));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task VisualStreamingPdfPrintsCompleteDataInSavedOrderWithExactPivotAndFormulaReferences()
    {
        var root=Directory.CreateTempSubdirectory("report-visual-pdf-").FullName;
        try
        {
            var config=ChunkConfig(root);
            config["Report:EnableIndependentVisualLayout"]="true";
            config["Report:EnableIndependentPivotPreview"]="true";
            config["Report:EnableIndependentLayoutExpressions"]="true";
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var producer=ChunkProducer(storage,config);
            var id=Guid.NewGuid();var omittedId=Guid.NewGuid();var secondId=Guid.NewGuid();
            var fields=new[]{Field(1,"گروه"),Field(2,"ستون")};
            var measure=Guid.NewGuid();
            var pivot=new ReportAdvancedPivotDefinition(2,id,new[]{TableLayoutField.From(fields[0])},new[]{TableLayoutField.From(fields[1])},
                new[]{new ReportPivotMeasure(measure,"تعداد","countRows")});
            LayoutExpressionProgram Formula(string scope)=>new(1,id,scope,Array.Empty<LayoutExpressionBinding>(),
                new[]{new LayoutExpressionDefinition(Guid.NewGuid(),"نتیجه","number",new("literal",LiteralType:"number",Literal:"104"))});
            var rowProgram=Formula("row");var summaryProgram=Formula("dataset");
            var rowInfo=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),"فرمول", "row",
                IndependentExpressionExportPresentation.Columns(rowProgram)) with{SourceDatasetGuid=id,ExpressionScope="row"};
            var summaryInfo=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),"فرمول","dataset",
                IndependentExpressionExportPresentation.Columns(summaryProgram)) with{SourceDatasetGuid=id,ExpressionScope="dataset"};
            var draft=new IndependentVisualLayout(1,new IndependentVisualBlock[]{
                new(Guid.NewGuid(),"text",Text:"VISUAL-START",TextStyle:"title",Alignment:"center"),
                new(Guid.NewGuid(),"pivotChart",id,MeasureGuid:measure,ChartMode:"stacked"),
                new(Guid.NewGuid(),"table",id),
                new(Guid.NewGuid(),"rowExpressions",id),
                new(Guid.NewGuid(),"pivot",id),
                new(Guid.NewGuid(),"datasetExpressions",id),
                new(Guid.NewGuid(),"pageBreak"),
                new(Guid.NewGuid(),"table",secondId),
                new(Guid.NewGuid(),"signature",Text:"VISUAL-END",TextStyle:"body",Alignment:"end")});
            var doc=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>()){
                VisualLayout=draft,Pivots=new[]{pivot},Expressions=new[]{rowProgram,summaryProgram}};
            var report=new IndependentStreamingReport(Guid.NewGuid(),"گزارش",Guid.NewGuid(),doc);
            await using var main=await storage.Capture(2,async(sink,ct)=>{
                for(var i=0;i<104;i++)await sink(new[]{i%2==0?"A":"B","X"},ct);
                return 104;
            });
            await using var rowSpool=await storage.Capture(1,async(sink,ct)=>{
                for(var i=0;i<104;i++)await sink(new[]{"104"},ct);
                return 104;
            });
            await using var summarySpool=await storage.Capture(1,async(sink,ct)=>{await sink(new[]{"104"},ct);return 1;});
            var secondFields=new[]{Field(1,"اندازه")};
            await using var second=await storage.Capture(1,async(sink,ct)=>{
                await sink(new[]{"SECOND-1"},ct);await sink(new[]{"SECOND-2"},ct);return 2;
            });
            await using var omitted=await storage.Capture(2,async(sink,ct)=>{await sink(new[]{"UNREFERENCED","DATA"},ct);return 1;});
            await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(report,
                new Infrastructure.Services.IndependentSpooledDataset[]{
                    new(new(id,"TABLE",fields),main),new(rowInfo,rowSpool),new(summaryInfo,summarySpool),
                    new(new(omittedId,"UNREFERENCED",fields),omitted),new(new(secondId,"SECOND",secondFields),second)});
            var docs=new List<IndependentPdfDocument>();
            var count=await producer.Produce(snapshot,(part,_)=>{docs.Add(part);return ValueTask.CompletedTask;});
            Assert.Equal((long)docs.Count,count);
            Assert.All(docs,part=>{
                Assert.NotNull(part.Flow);Assert.False(part.SampleOnly);
                Assert.InRange(part.Datasets.Sum(d=>d.Rows.Count),0,30);
            });
            var blocks=docs.SelectMany(part=>part.Flow!).ToArray();
            Assert.Equal("VISUAL-START",blocks[0].Text);
            var chart=Assert.Single(blocks.Where(b=>b.Kind=="chart")).Chart!;
            Assert.Equal("stacked",chart.Mode);Assert.Equal(104L,chart.SourceRows);
            Assert.Equal(new[]{"52","52"},Assert.Single(chart.Series).Values);
            var datasets=docs.SelectMany(part=>part.Datasets).ToArray();
            Assert.DoesNotContain(datasets,d=>d.Label=="UNREFERENCED");
            Assert.Equal(104,datasets.Where(d=>d.Label=="TABLE").Sum(d=>d.Rows.Count));
            Assert.Equal(new[]{"SECOND-1","SECOND-2"},datasets.Where(d=>d.Label=="SECOND").SelectMany(d=>d.Rows).Select(row=>Assert.Single(row)));
            Assert.All(datasets.Where(d=>d.Label=="SECOND"),d=>Assert.Single(d.Columns));
            Assert.Equal(104,datasets.Where(d=>d.Label==rowInfo.Label).Sum(d=>d.Rows.Count));
            Assert.Equal(1,datasets.Where(d=>d.Label==summaryInfo.Label).Sum(d=>d.Rows.Count));
            Assert.Contains(datasets,d=>d.Footer?.Summaries.Any(x=>x.Cells.Any(c=>c.Text=="104"))==true);
            Assert.Equal("VISUAL-END",blocks[^1].Text);
            Assert.Equal("signature",blocks[^1].Kind);
            Assert.All(docs[^1].Datasets,d=>Assert.Equal("SECOND",d.Label));
            using(var writer=new StringWriter())
            {
                foreach(var part in docs)IndependentReportPrintHtml.Write(part,writer);
                var html=writer.ToString();
                Assert.Contains("<svg",html);
                Assert.DoesNotContain("پیش‌نمایش چاپ — نمونه داده",html);
                Assert.DoesNotContain("UNREFERENCED",html);
                Assert.True(html.IndexOf("VISUAL-START",StringComparison.Ordinal)<html.IndexOf("<svg",StringComparison.Ordinal));
                Assert.True(html.IndexOf("<svg",StringComparison.Ordinal)<html.IndexOf("VISUAL-END",StringComparison.Ordinal));
                Assert.Contains("SECOND-1",html);Assert.Contains("SECOND-2",html);
                Assert.True(html.IndexOf("TABLE",StringComparison.Ordinal)<html.IndexOf("SECOND-1",StringComparison.Ordinal));
                Assert.True(html.IndexOf("SECOND-1",StringComparison.Ordinal)<html.IndexOf("SECOND-2",StringComparison.Ordinal));
                Assert.True(html.IndexOf("SECOND-2",StringComparison.Ordinal)<html.IndexOf("VISUAL-END",StringComparison.Ordinal));
            }
            config["Report:EnableIndependentPivotPreview"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>producer.Produce(snapshot,(_,_)=>ValueTask.CompletedTask));
            config["Report:EnableIndependentPivotPreview"]="true";
            config["Report:EnableIndependentVisualLayout"]="false";
            docs.Clear();await producer.Produce(snapshot,(part,_)=>{docs.Add(part);return ValueTask.CompletedTask;});
            Assert.All(docs,part=>Assert.Null(part.Flow));
            Assert.Contains(docs.SelectMany(part=>part.Datasets),d=>d.Label=="UNREFERENCED");
            config["Report:EnableIndependentVisualLayout"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>producer.Produce(snapshot,(_,_)=>{
                config["Report:EnableIndependentVisualLayout"]="false";return ValueTask.CompletedTask;
            }));
        }
        finally{Directory.Delete(root,true);}
    }

}
