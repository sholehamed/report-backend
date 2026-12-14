using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportTableGroupingContractTests
{
    private static (ReportTableLayout Table,IndependentDatasetSchema Schema,TableGrouping Grouping,ReportTableFooter Footer) Setup()
    {
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),new CustomQueryVerifiedColumn[]{
            new(1,"عنوان",231,"nvarchar(100)",200,0,0,true),
            new(2,"تعداد",56,"int",4,10,0,true),
            new(3,"کل",56,"int",4,10,0,true)
        });
        var cols=schema.Columns.Select(c=>new TableLayoutColumn(Guid.NewGuid(),TableLayoutField.From(c),120,"start")).ToArray();
        var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,cols,
            cols.Select(c=>new TableHeaderNode(Guid.NewGuid(),"عنوان",c.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
        var grouping=new TableGrouping(1,Guid.NewGuid(),new[]{cols[0].ColumnGuid});
        TableFooterRow Row(string op,Guid? value=null,Guid? denominator=null)=>new(new[]{
            new TableFooterCell(Guid.NewGuid(),cols[0].ColumnGuid,3,"aggregate",Operation:op,ValueColumnGuid:value,DenominatorColumnGuid:denominator)
        });
        var footer=new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,"group",grouping.GroupingGuid,new[]{
            Row("countRows"),Row("sum",cols[1].ColumnGuid),Row("percent",cols[1].ColumnGuid,cols[2].ColumnGuid)
        });
        return (table,schema,grouping,footer);
    }
    private static TableFooterSnapshot Snapshot(ReportTableLayout table,params string?[][] rows)
        =>new(table.DatasetGuid,"dataset",null,true,rows);

    [Fact]
    public void SeparatesNullEmptyCaseAndComputesWeightedGroupTotals()
    {
        var x=Setup();
        var rows=Snapshot(x.Table,new[]{"a","10","20"},new[]{"a","9","180"},new[]{"A","1","2"},
            new string?[]{null,"5","0"},new[]{"","2","4"},new string?[]{"a",null,null});
        var result=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,rows);
        Assert.Equal(new string?[]{null,"","A","a"},result.Select(g=>Assert.Single(g.Key)));
        Assert.Equal(new[]{1,1,1,3},result.Select(g=>g.RowCount));
        Assert.Equal(new string?[]{"1","5",null},result[0].Cells.Select(c=>c.Value));
        Assert.Equal(new[]{"3","19","9.5"},result[3].Cells.Select(c=>c.Value));
        var reverse=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            rows with{Rows=rows.Rows.Reverse().ToArray()});
        Assert.Equal(result.SelectMany(g=>g.Key).ToArray(),reverse.SelectMany(g=>g.Key).ToArray());
        Assert.Equal(result.SelectMany(g=>g.Cells).ToArray(),reverse.SelectMany(g=>g.Cells).ToArray());
    }

    [Fact]
    public void CompositeKeysAreOrderedAndFrozenWithoutDelimiterCollisions()
    {
        var x=Setup();
        var ids=new[]{x.Table.Columns[0].ColumnGuid,x.Table.Columns[1].ColumnGuid};
        var grouping=x.Grouping with{KeyColumnGuids=ids};
        var frozen=ReportTableGroupingContract.Freeze(x.Table,x.Schema,grouping);
        ids[0]=Guid.Empty;
        var groups=ReportTableGroupingContract.Evaluate(x.Table,x.Schema,frozen,x.Footer,
            Snapshot(x.Table,new[]{"x|1","2","4"},new[]{"x","12","24"},new[]{"x","2","4"},new[]{"x","2","8"}));
        Assert.Equal(3,groups.Count);
        Assert.Equal(new string?[]{"x","12"},groups[0].Key);
        Assert.Equal(new string?[]{"x","2"},groups[1].Key);
        Assert.Equal(2,groups[1].RowCount);
        Assert.Equal("4",groups[1].Cells[1].Value);
        Assert.Equal(new string?[]{"x|1","2"},groups[2].Key);
        Assert.Throws<NotSupportedException>(()=>((IList<Guid>)frozen.KeyColumnGuids).Clear());
    }

    [Fact]
    public void RequiresCompleteMatchingDatasetAndValidGroupingTemplate()
    {
        var x=Setup();var rows=Snapshot(x.Table,new[]{"a","1","2"});
        foreach(var bad in new[]{
            rows with{Complete=false},rows with{Scope="visibleRows"},rows with{Scope="group",GroupGuid=x.Grouping.GroupingGuid},
            rows with{DatasetGuid=Guid.NewGuid()},rows with{GroupGuid=Guid.NewGuid()},rows with{Rows=new[]{new[]{"a"}}}
        })Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,bad));
        foreach(var bad in new[]{
            x.Grouping with{ContractVersion=2},x.Grouping with{GroupingGuid=Guid.Empty},
            x.Grouping with{KeyColumnGuids=Array.Empty<Guid>()},
            x.Grouping with{KeyColumnGuids=new[]{Guid.NewGuid()}},
            x.Grouping with{KeyColumnGuids=new[]{x.Grouping.KeyColumnGuids[0],x.Grouping.KeyColumnGuids[0]}}
        })Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,bad,x.Footer,rows));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,
            x.Footer with{GroupGuid=Guid.NewGuid()},rows));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,
            x.Footer with{Scope="dataset",GroupGuid=null},rows));
        Assert.Empty(ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,Snapshot(x.Table)));
    }

    [Fact]
    public void RejectsUnsupportedGroupingTypesAndDuplicateUnderlyingOrdinals()
    {
        var x=Setup();
        var schema=x.Schema with{Columns=x.Schema.Columns.Select(c=>c.Ordinal==1?c with{SqlType=62}:c).ToArray()};
        var table=x.Table with{Columns=x.Table.Columns.Select(c=>c.Field.Ordinal==1?c with{Field=TableLayoutField.From(schema.Columns[0])}:c).ToArray()};
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Freeze(table,schema,x.Grouping));
        var duplicate=x.Table.Columns[1] with{Field=x.Table.Columns[0].Field};
        table=x.Table with{Columns=new[]{x.Table.Columns[0],duplicate,x.Table.Columns[2]}};
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Freeze(table,x.Schema,
            x.Grouping with{KeyColumnGuids=new[]{table.Columns[0].ColumnGuid,table.Columns[1].ColumnGuid}}));
    }

    [Fact]
    public void RejectsResourceOverflowAndCancellationWithoutPartialResult()
    {
        var x=Setup();
        var rows=Enumerable.Range(0,256).Select(i=>new[]{i.ToString(),"1","2"}).ToArray();
        Assert.Equal(256,ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,Snapshot(x.Table,rows)).Count);
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,rows.Append(new[]{"overflow","1","2"}).ToArray())));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,new[]{new string('x',257),"1","2"})));
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,Enumerable.Repeat(new[]{"same","1","2"},10001).ToArray())));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>ReportTableGroupingContract.Evaluate(x.Table,x.Schema,x.Grouping,x.Footer,
            Snapshot(x.Table,rows),cts.Token));
    }
    [Fact]
    public void BoundsSubtotalCellCountEvenBelowGroupCountLimit()
    {
        var x=Setup();
        // Repeated display columns have separate IDs, but one actual grouping key.
        var cols=Enumerable.Range(0,33).Select(_=>new TableLayoutColumn(Guid.NewGuid(),
            TableLayoutField.From(x.Schema.Columns[0]),120,"start")).ToArray();
        var table=x.Table with{Columns=cols,Headers=cols.Select(col=>
            new TableHeaderNode(Guid.NewGuid(),"عنوان",col.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray()};
        var grouping=x.Grouping with{KeyColumnGuids=new[]{cols[0].ColumnGuid}};
        var footer=x.Footer with{Rows=new[]{new TableFooterRow(cols.Select(col=>
            new TableFooterCell(Guid.NewGuid(),col.ColumnGuid,1,"blank")).ToArray())}};
        var rows=Enumerable.Range(0,248).Select(i=>new[]{i.ToString(),"1","2"}).ToArray();
        Assert.Equal(248,ReportTableGroupingContract.Evaluate(table,x.Schema,grouping,footer,Snapshot(table,rows)).Count);
        Assert.Throws<ServiceExeption>(()=>ReportTableGroupingContract.Evaluate(table,x.Schema,grouping,footer,
            Snapshot(table,rows.Append(new[]{"overflow","1","2"}).ToArray())));
    }

}
