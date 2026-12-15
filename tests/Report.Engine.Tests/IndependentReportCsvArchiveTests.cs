using Microsoft.Extensions.Configuration;
using System.IO.Compression;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportCsvArchiveTests
{
    private static CustomQueryVerifiedColumn Field(int ordinal,string label)
        =>new(ordinal,label,231,"nvarchar",100,0,0,true);

    private static IndependentExportDataset Plain(string label,params string?[][] rows)
        =>new(Guid.NewGuid(),label,new[]{Field(1,"عنوان"),Field(2,"مقدار")},rows,null,Math.Min(100,rows.Length));

    private static Dictionary<string,string> Read(IndependentExportSnapshot snapshot)
    {
        using var buffer=new MemoryStream(IndependentReportCsvArchive.Render(snapshot));
        using var archive=new ZipArchive(buffer,ZipArchiveMode.Read);
        return archive.Entries.ToDictionary(e=>e.FullName,e=>{
            using var stream=e.Open();
            using var bytes=new MemoryStream();stream.CopyTo(bytes);
            Assert.Equal(new byte[]{0xef,0xbb,0xbf},bytes.ToArray().Take(3).ToArray());
            return Encoding.UTF8.GetString(bytes.ToArray().Skip(3).ToArray());
        });
    }

    private static IndependentExportSnapshot Snapshot(params IndependentExportDataset[] datasets)
        =>new(Guid.NewGuid(),"گزارش آزمایشی",Guid.NewGuid(),datasets);

    [Fact]
    public void ExportsSeparateCompleteDatasetsWithSafeEntryNamesAndEscapedCells()
    {
        var rows=Enumerable.Range(0,104).Select(i=>new string?[]{i.ToString(),"12.34"}).ToArray();
        var plain=Plain("../outside",rows);
        var dangerous=Plain("=HYPERLINK",new[]{"=1+1","a,\"b\"\r\nc"},new[]{" -1+1","-12.34"},
            new[]{"\t@SUM(1)","+cmd"},new string?[]{null,""});
        var files=Read(Snapshot(plain,dangerous));
        Assert.Equal(3,files.Count);
        Assert.Equal(105,files["dataset-001.csv"].Split("\r\n",StringSplitOptions.RemoveEmptyEntries).Length);
        Assert.Contains("\"103\",\"12.34\"\r\n",files["dataset-001.csv"]);
        Assert.Contains("\"'=1+1\",\"a,\"\"b\"\"\r\nc\"\r\n",files["dataset-002.csv"]);
        Assert.Contains("\"' -1+1\",\"-12.34\"",files["dataset-002.csv"]);
        Assert.Contains("\"'\t@SUM(1)\",\"'+cmd\"",files["dataset-002.csv"]);
        Assert.Contains("\"\",\"\"\r\n",files["dataset-002.csv"]);
        Assert.Contains("\"'=HYPERLINK\"",files["report-index.csv"]);
        Assert.Contains("\"104\",\"100\"",files["report-index.csv"]);
    }

    private static IndependentExportDataset Designed(string scope)
    {
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),new[]{Field(1,"یک"),Field(2,"دو")});
        var cols=schema.Columns.Reverse().Select(c=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(c),120,"start")).ToArray();
        var leaves=cols.Select((c,i)=>new TableHeaderNode(Guid.NewGuid(),"برگ "+(i+1),c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray();
        var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,cols,
            new[]{new TableHeaderNode(Guid.NewGuid(),"سربرگ",null,leaves)},true);
        var header=ReportTableLayoutContract.Compile(table,schema);
        var grouping=scope=="group"?new TableGrouping(1,Guid.NewGuid(),new[]{cols[0].ColumnGuid}):null;
        var cell=new TableFooterCell(Guid.NewGuid(),cols[0].ColumnGuid,2,"aggregate",Operation:"countRows");
        var footer=new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,scope,grouping?.GroupingGuid,new[]{new TableFooterRow(new[]{cell})});
        var rows=Enumerable.Range(0,104).Select(i=>(IReadOnlyList<string?>)new string?[]{null,"x"}).ToArray();
        var value=new TableFooterValue(cell.CellGuid,0,0,2,"aggregate",scope=="visibleRows"?"100":"104");
        var rendered=new IndependentRenderedTable(header,footer,grouping,
            grouping==null?new[]{value}:Array.Empty<TableFooterValue>(),
            grouping==null?Array.Empty<TableGroupSubtotal>():new[]{new TableGroupSubtotal(new string?[]{null},104,new[]{value})});
        return new(schema.DatasetGuid,"مجموعه",schema.Columns.Reverse().ToArray(),rows,rendered,100);
    }

    [Fact]
    public void PreservesNestedHeaderGridAndExplicitVisibleScope()
    {
        var files=Read(Snapshot(Designed("visibleRows")));
        Assert.StartsWith("\"سربرگ\",\"\"\r\n\"برگ 1\",\"برگ 2\"\r\n",files["dataset-001.csv"]);
        Assert.Contains("\"فقط نمونه پیش‌نمایش (نه کل خروجی)\",\"100\",\"1\",\"100\",\"\"\r\n",files["dataset-001-summary.csv"]);
        Assert.Contains("\"104\",\"100\",\"فقط نمونه پیش‌نمایش (نه کل خروجی)\",\"2\"",files["report-index.csv"]);
    }

    [Fact]
    public void EmitsSeparateGroupSummaryWithNullKeyTypeAndCompleteCount()
    {
        var files=Read(Snapshot(Designed("group")));
        Assert.Contains("\"کلید: برگ 1\",\"نوع کلید\"",files["dataset-001-summary.csv"]);
        Assert.Contains("\"\",\"NULL\",\"104\",\"1\",\"104\",\"\"\r\n",files["dataset-001-summary.csv"]);
        Assert.Contains("گروه‌های کل داده مجاز",files["report-index.csv"]);
    }

    [Fact]
    public void RejectsMalformedRowShapeAndCancellationRatherThanReturningPartialArchive()
    {
        Assert.Throws<ServiceExeption>(()=>IndependentReportCsvArchive.Render(Snapshot(Plain("bad",new[]{"one"}))));
        using var ct=new CancellationTokenSource();ct.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>IndependentReportCsvArchive.Render(Snapshot(Plain("cancel")),ct.Token));
    }
    [Fact]
    public async Task StreamingArchiveMatchesBufferedProjectionHeaderEscapingAndGroupSummary()
    {
        var root=Directory.CreateTempSubdirectory("report-streaming-csv-").FullName;
        try
        {
            var config=Config(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var renderer=Renderer(storage,config);
            foreach(var scope in new[]{"visibleRows","dataset","group"})
            {
                var designed=Designed(scope);
                var plain=Plain("../outside",new[]{"=1+1","a,\"b\"\r\nc"},new[]{" -1+1","-12.34"},
                    new[]{"\t@SUM(1)","+cmd"},new string?[]{null,""});
                var expected=Snapshot(plain,designed);
                var table=designed.Table!;
                var layout=new IndependentLayoutDocument(1,new[]{new IndependentTableDesign(table.Header.Layout,table.Footer,table.Grouping)});
                var fullSchema=designed.Columns.OrderBy(c=>c.Ordinal).ToArray();
                await using var a=await storage.Capture(2,async(sink,ct)=>{
                    foreach(var row in plain.Rows)await sink(row,ct);
                    return plain.Rows.Count;
                });
                await using var b=await storage.Capture(2,async(sink,ct)=>{
                    foreach(var row in designed.Rows)await sink(row.Reverse().ToArray(),ct);
                    return designed.Rows.Count;
                });
                await using var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                    new IndependentStreamingReport(expected.ReportGuid,expected.Name,expected.RevisionGuid,layout),
                    new Infrastructure.Services.IndependentSpooledDataset[]{
                        new(new IndependentStreamingDataset(plain.DatasetGuid,plain.Label,plain.Columns),a),
                        new(new IndependentStreamingDataset(designed.DatasetGuid,designed.Label,fullSchema),b)
                    });
                using var buffer=new MemoryStream();
                await renderer.Render(snapshot,buffer);
                Assert.Equal(0L,buffer.Position);
                using var zip=new ZipArchive(buffer,ZipArchiveMode.Read,true);
                var expectedFiles=Read(expected);
                Assert.Equal(expectedFiles.Count,zip.Entries.Count);
                foreach(var entry in zip.Entries)
                {
                    using var stream=entry.Open();
                    using var raw=new MemoryStream();
                    await stream.CopyToAsync(raw);
                    Assert.Equal(new byte[]{0xef,0xbb,0xbf},raw.ToArray().Take(3).ToArray());
                    Assert.Equal(expectedFiles[entry.FullName],Encoding.UTF8.GetString(raw.ToArray().Skip(3).ToArray()));
                }
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    [Fact]
    public async Task StreamsOneHundredThousandRowsToDiskAndRejectsBudgetOrCancellation()
    {
        var root=Directory.CreateTempSubdirectory("report-large-csv-").FullName;
        try
        {
            var config=Config(root);
            var storage=new Infrastructure.Services.IndependentExportRowSpoolStorage(config);
            var renderer=Renderer(storage,config);
            var id=Guid.NewGuid();
            var columns=new[]{Field(1,"عنوان"),Field(2,"مقدار")};
            await using(var rows=await storage.Capture(2,async(sink,ct)=>{
                for(var i=1;i<=100000;i++)
                    await sink(new[]{i.ToString(System.Globalization.CultureInfo.InvariantCulture),"سلام"},ct);
                return 100000;
            }))
            await using(var snapshot=new Infrastructure.Services.IndependentSpooledReport(
                new IndependentStreamingReport(Guid.NewGuid(),"گزارش",null,null),
                new[]{new Infrastructure.Services.IndependentSpooledDataset(new(id,"مجموعه",columns),rows)}))
            {
                var path=Path.Combine(root,"fixture.zip");
                await using(var file=new FileStream(path,FileMode.CreateNew,FileAccess.ReadWrite,FileShare.None,65536,
                    FileOptions.Asynchronous|FileOptions.DeleteOnClose))
                {
                    await renderer.Render(snapshot,file);
                    using var zip=new ZipArchive(file,ZipArchiveMode.Read,true);
                    using(var reader=new StreamReader(zip.GetEntry("dataset-001.csv")!.Open(),Encoding.UTF8))
                    {
                        Assert.Equal("\"عنوان\",\"مقدار\"",await reader.ReadLineAsync());
                        for(var i=1;i<=100000;i++)
                            Assert.Equal("\""+i.ToString(System.Globalization.CultureInfo.InvariantCulture)+"\",\"سلام\"",await reader.ReadLineAsync());
                        Assert.Null(await reader.ReadLineAsync());
                    }
                    using var index=new StreamReader(zip.GetEntry("report-index.csv")!.Open(),Encoding.UTF8);
                    Assert.Contains("\"100000\",\"100\"",await index.ReadToEndAsync());
                }
                config["ReportExport:Jobs:StreamingCsv:MaxUncompressedBytes"]="128";
                using(var failed=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>renderer.Render(snapshot,failed));
                config["ReportExport:Jobs:StreamingCsv:MaxUncompressedBytes"]=null;
                config["ReportExport:Jobs:StreamingCsv:Enabled"]="false";
                using(var disabled=new MemoryStream())
                    await Assert.ThrowsAsync<ServiceExeption>(()=>renderer.Render(snapshot,disabled));
                config["ReportExport:Jobs:StreamingCsv:Enabled"]="true";
                using var cancel=new CancellationTokenSource();cancel.Cancel();
                using(var cancelled=new MemoryStream())
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>renderer.Render(snapshot,cancelled,cancel.Token));
            }
            Assert.Empty(Directory.GetFileSystemEntries(root));
        }
        finally{Directory.Delete(root,true);}
    }

    private static Microsoft.Extensions.Configuration.IConfigurationRoot Config(string root)
        =>new Microsoft.Extensions.Configuration.ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Jobs:Spool:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Root"]=root,
            ["ReportExport:Jobs:Spool:Sort:Enabled"]="true",
            ["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="17",
            ["ReportExport:Jobs:StreamingCsv:Enabled"]="true"
        }).Build();

    private static Infrastructure.Services.IndependentStreamingCsvArchive Renderer(
        Infrastructure.Services.IndependentExportRowSpoolStorage storage,Microsoft.Extensions.Configuration.IConfiguration config)
        =>new(new Infrastructure.Services.IndependentExternalGroupEvaluator(
            new Infrastructure.Services.IndependentExportExternalSort(storage,config),config),config);

}
