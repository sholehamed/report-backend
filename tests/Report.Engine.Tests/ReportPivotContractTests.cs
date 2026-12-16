using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPivotContractTests
{
    private static (IndependentDatasetSchema Schema,ReportPivotDefinition Definition) Setup(string operation="avg")
    {
        var fields=new[]{
            new CustomQueryVerifiedColumn(1,"پروژه",231,"nvarchar",40,0,0,true),
            new CustomQueryVerifiedColumn(2,"نوع",231,"nvarchar",40,0,0,true),
            new CustomQueryVerifiedColumn(3,"مقدار",106,"decimal",13,28,8,true)};
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),fields);
        return (schema,new(1,schema.DatasetGuid,TableLayoutField.From(fields[0]),TableLayoutField.From(fields[1]),
            operation,operation=="countRows"?null:TableLayoutField.From(fields[2])));
    }

    [Fact]
    public void ComputesTotalsFromUnderlyingRowsNotAveragesOfCells()
    {
        var (schema,def)=Setup();
        var result=ReportPivotContract.Evaluate(schema,def,new string?[][]{
            new[]{"B","X","100"},new[]{"A","X","10"},new[]{"A","X","20"},new[]{"A","Y","30"},
            new string?[]{"B","Y",null}});
        Assert.Equal(5,result.SourceRows);
        Assert.Equal(new[]{"X","Y"},result.Columns);
        Assert.Equal(new[]{"A","B"},result.Rows.Select(r=>r.Category));
        Assert.Equal(new[]{"15","30"},result.Rows[0].Cells);
        Assert.Equal("20",result.Rows[0].Total);
        Assert.Equal(new string?[]{"100",null},result.Rows[1].Cells);
        Assert.Equal(new[]{"43.333333","30"},result.ColumnTotals);
        Assert.Equal("40",result.GrandTotal);
    }

    [Fact]
    public void PreservesNullEmptyAndCaseAndDoesNotInventMissingCounts()
    {
        var (schema,def)=Setup("countRows");
        var result=ReportPivotContract.Evaluate(schema,def,new string?[][]{
            new string?[]{null,"X",null},new[]{"","x","0"},new[]{"A","X","2"},new[]{"a","x","3"}});
        Assert.Equal(new string?[]{null,"","A","a"},result.Rows.Select(r=>r.Category));
        Assert.Equal(new[]{"X","x"},result.Columns);
        Assert.Equal(new[]{"1","0"},result.Rows[0].Cells);
        Assert.Equal(new[]{"0","1"},result.Rows[1].Cells);
        Assert.Equal(new[]{"2","2"},result.ColumnTotals);
        Assert.Equal("4",result.GrandTotal);
        var count=def with{Operation="count",Value=TableLayoutField.From(schema.Columns[2])};
        Assert.Equal("0",ReportPivotContract.Evaluate(schema,count,new string?[][]{new string?[]{null,null,null}}).GrandTotal);
    }

    [Fact]
    public void UsesExactNumericArithmeticAndHandlesEmptyData()
    {
        var (schema,def)=Setup("sum");
        var result=ReportPivotContract.Evaluate(schema,def,new[]{
            new[]{"A","X","99999999999999999999.99999999"},new[]{"A","Y","99999999999999999999.99999998"}});
        Assert.Equal("199999999999999999999.99999997",result.GrandTotal);
        var empty=ReportPivotContract.Evaluate(schema,def,Array.Empty<string?[]>());
        Assert.Empty(empty.Columns);Assert.Empty(empty.Rows);Assert.Null(empty.GrandTotal);
    }

    [Fact]
    public void RejectsDriftMalformedRowsAndCardinalityRatherThanTruncating()
    {
        var (schema,def)=Setup();
        foreach(var bad in new[]{def with{ContractVersion=2},def with{DatasetGuid=Guid.NewGuid()},
            def with{Column=def.Row},def with{Value=def.Row},def with{Operation="eval"},
            def with{Row=def.Row with{Scale=2}}})
            Assert.Throws<ServiceExeption>(()=>ReportPivotContract.Freeze(schema,bad));
        Assert.Throws<ServiceExeption>(()=>ReportPivotContract.Evaluate(schema,def,new[]{new[]{"A","X","NaN"}}));
        Assert.Throws<ServiceExeption>(()=>ReportPivotContract.Evaluate(schema,def,new[]{new[]{"A","X"}}));
        Assert.Throws<ServiceExeption>(()=>ReportPivotContract.Evaluate(schema,def,Enumerable.Range(0,65)
            .Select(i=>new[]{"A",i.ToString(),"1"}).ToArray()));
        Assert.Throws<ServiceExeption>(()=>ReportPivotContract.Evaluate(schema,def,Enumerable.Range(0,257)
            .Select(i=>new[]{i.ToString(),"X","1"}).ToArray()));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>ReportPivotContract.Evaluate(schema,def,Array.Empty<string?[]>(),cts.Token));
    }
}
