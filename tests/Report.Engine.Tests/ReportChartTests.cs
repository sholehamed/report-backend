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
    [Fact]
    public void PivotChartsUseOnlyLeafCellsPreserveNullsAndSupportTranspose()
    {
        var id=Guid.NewGuid();var m=Guid.NewGuid();
        var ra=Guid.NewGuid();var rb=Guid.NewGuid();var ca=Guid.NewGuid();var cb=Guid.NewGuid();var value=Guid.NewGuid();
        var definition=new LegacyPivotRequest(new[]{ra,rb},new[]{ca,cb},new[]{new LegacyPivotMeasure(m,"میانگین","avg",value)},true,true);
        var chart=new ChartDefinition(Guid.NewGuid(),"آمار","bar",null,new(),true,false){PivotMeasureGuid=m};
        ReportAdvancedPivotRow Row(string?[] key,params string?[] cells)=>new(key,cells.Select(v=>(IReadOnlyList<string?>)new string?[]{v}).ToArray(),new string?[]{"999"});
        var matrix=new ReportAdvancedPivotResult(id,45000,new[]{new ReportPivotMeasure(m,"میانگین","avg")},
            new IReadOnlyList<string?>[]{new[]{"روزانه","زن"},new[]{"روزانه","مرد"},new[]{"روزانه"}},
            new[]{Row(new[]{"A","1"},"40","50","999"),Row(new[]{"A","2"},null,"5","999"),Row(new[]{"A"},"999","999","999")},
            new IReadOnlyList<string?>[]{new[]{"999"},new[]{"999"},new[]{"999"}},new[]{"999"});
        var restored=Assert.Single(ChartDocument.Read(ChartDocument.Write(new(){chart})));
        Assert.Equal(m,restored.PivotMeasureGuid);
        var data=ChartDocument.BuildPivot(restored,definition,matrix);
        Assert.Equal(new[]{"A / 1","A / 2"},data.Labels);
        Assert.Equal(new[]{"روزانه / زن","روزانه / مرد"},data.Series.Select(s=>s.Label));
        Assert.Equal(new double?[]{40,null},data.Series[0].Values);
        Assert.Equal(new double?[]{50,5},data.Series[1].Values);
        var transposed=ChartDocument.BuildPivot(chart with{PivotTranspose=true},definition,matrix);
        Assert.Equal(new[]{"روزانه / زن","روزانه / مرد"},transposed.Labels);
        Assert.Equal(new double?[]{40,50},transposed.Series[0].Values);
        Assert.Throws<ServiceExeption>(()=>ChartDocument.Validate(chart,Array.Empty<TableConfig>()));
        Assert.Throws<ServiceExeption>(()=>ChartDocument.Validate(chart with{Type="pie"},Array.Empty<TableConfig>(),definition));
        Assert.Throws<ServiceExeption>(()=>ChartDocument.Validate(chart with{PivotMeasureGuid=Guid.NewGuid()},Array.Empty<TableConfig>(),definition));
        Assert.False(ReportOutputVisibility.ChartVisible(chart,new HashSet<Guid>{ra,rb,ca,cb},definition));
        Assert.True(ReportOutputVisibility.ChartVisible(chart,new HashSet<Guid>{ra,rb,ca,cb,value},definition));
        Assert.Empty(ChartDocument.ProjectSavedPivot(ChartDocument.Write(new(){chart with{PivotMeasureGuid=Guid.NewGuid()}}),definition,matrix));
    }
}
