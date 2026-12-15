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
}
