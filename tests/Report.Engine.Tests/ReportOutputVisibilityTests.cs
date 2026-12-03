using Application.Core.Report_core.Queries;
using Xunit;
namespace Report.Engine.Tests;
public class ReportOutputVisibilityTests
{
    [Fact]
    public void ProjectionKeepsOnlyGrantedFieldsWithoutChangingDefinitions()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();
        var original=new List<OutputColumnDefinition>{new(Guid.NewGuid(),a,"raw","Name",null),new(Guid.NewGuid(),b,"sum","Salary",null),new(Guid.NewGuid(),a,"count","Count",null)};
        var visible=ReportOutputVisibility.Select(original,new[]{a});
        Assert.Equal(new[]{original[0],original[2]},visible);Assert.Equal(3,original.Count);
        Assert.Empty(ReportOutputVisibility.Select(original,Array.Empty<Guid>()));
        var chart=new ChartDefinition(Guid.NewGuid(),"Salary","bar",original[0].Guid,new(){original[1].Guid},true,false);
        Assert.False(ReportOutputVisibility.ChartVisible(chart,visible.Select(c=>c.Guid).ToHashSet()));
        Assert.True(ReportOutputVisibility.ChartVisible(chart with {MeasureGuids=new(){original[2].Guid}},visible.Select(c=>c.Guid).ToHashSet()));
    }
}
