using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;
namespace Report.Engine.Tests;
public class ReportChartTests
{
    [Fact]
    public void KeepsOutputIdsAndNullsAndRejectsDuplicateDimensions()
    {
        var dim=Guid.NewGuid();var measure=Guid.NewGuid();
        var cols=new[]{new TableConfig{OutputGuid=dim,Name="d",PersianName="Gender"},new TableConfig{OutputGuid=measure,Name="n",PersianName="Count",IsNumeric=true}};
        var chart=new ChartDefinition(Guid.NewGuid(),"Gender","doughnut",dim,new(){measure},true,true);
        var restored=Assert.Single(ChartDocument.Read(ChartDocument.Write(new(){chart})));
        Assert.Equal(chart.Guid,restored.Guid);Assert.Equal(dim,restored.DimensionGuid);
        object[] rows={new Dictionary<string,object>{{"d","A"},{"n",150L}},new Dictionary<string,object>{{"d","B"},{"n",DBNull.Value}}};
        var result=ChartDocument.Build(restored,cols,rows);
        Assert.Equal(new[]{"A","B"},result.Labels);
        Assert.Equal(new double?[]{150,null},result.Series[0].Values);
        Assert.Throws<ServiceExeption>(()=>ChartDocument.Build(restored,cols,new[]{rows[0],rows[0]}));
        Assert.Throws<ServiceExeption>(()=>ChartDocument.Validate(chart with{MeasureGuids=new(){dim}},cols));
        Assert.Contains("TOP (1001)",ChartDocument.BuildSql("SELECT 1 AS d,2 AS n",cols));
    }
}
