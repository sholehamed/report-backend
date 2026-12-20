using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPdfChartsTests
{
    [Fact]
    public void ProjectsOnlyAuthorizedOutputColumnsFromExactExportRows()
    {
        var dim=Guid.NewGuid();var value=Guid.NewGuid();var hidden=Guid.NewGuid();
        var columns=new[]{new TableConfig{OutputGuid=dim,Name="d",PersianName="گروه"},new TableConfig{OutputGuid=value,Name="v",PersianName="تعداد",IsNumeric=true}};
        var allowed=new ChartDefinition(Guid.NewGuid(),"مجاز","bar",dim,new(){value},true,true);
        var forbidden=new ChartDefinition(Guid.NewGuid(),"غیرمجاز","bar",dim,new(){hidden},true,true);
        var json=ChartDocument.Write(new(){allowed,forbidden});
        var data=ReportPdfCharts.ProjectOrdinary(json,columns,new object?[][]{new object?[]{"الف",12},new object?[]{"ب",null}});
        var shown=Assert.Single(data);
        Assert.Equal(allowed.Guid,shown.Definition.Guid);
        Assert.Null(shown.Error);
        Assert.Equal(new[]{"الف","ب"},shown.Labels);
        Assert.Equal(new double?[]{12,null},Assert.Single(shown.Series).Values);
    }
}
