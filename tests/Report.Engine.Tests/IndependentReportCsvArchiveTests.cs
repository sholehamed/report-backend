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
}
