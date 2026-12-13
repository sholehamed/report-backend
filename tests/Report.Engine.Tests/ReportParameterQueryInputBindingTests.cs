using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportParameterQueryInputBindingTests
{
    private static CustomQueryDraft Draft()=>new(1,Guid.NewGuid(),"گزینه‌ها",
        "SELECT Id FROM dbo.LabRows WHERE Id >= @min AND Id <= @max AND OrgLocationGUID = @CurrentOrgLocationGUID",
        new[]{new CustomQueryParameter("@min","حداقل","integer",true,"user"),
              new CustomQueryParameter("@max","حداکثر","integer",false,"user"),
              new CustomQueryParameter("@CurrentOrgLocationGUID","سازمان","identifier",true,"system")});

    [Fact]
    public void BindsExactUserInputsIncludingZeroAndOptionalNullWithoutSystemOverride()
    {
        var values=ReportParameterQueryInputBinding.Bind(Draft(),new[]{
            new QueryLookupInput("@MIN","integer","0"),new QueryLookupInput("@max","integer",null)});
        Assert.Equal(2,values.Count);
        Assert.Equal("0",values["@min"]);
        Assert.Null(values["@MAX"]);
        Assert.False(values.ContainsKey("@CurrentOrgLocationGUID"));
    }

    [Fact]
    public void RejectsMissingDuplicateUnexpectedAndSystemInputs()
    {
        var draft=Draft();
        var min=new QueryLookupInput("@min","integer","1");
        var max=new QueryLookupInput("@max","integer","10");
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min,min with{Name="@MIN"}}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min,max with{Name="@unknown"}}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min,
            new QueryLookupInput("@CurrentOrgLocationGUID","identifier",Guid.NewGuid().ToString("D"))}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min,max,
            new QueryLookupInput("@CurrentOrgLocationGUID","identifier",Guid.NewGuid().ToString("D"))}));
    }

    [Fact]
    public void RejectsWrongTypeRequiredNullAndMalformedValue()
    {
        var draft=Draft();
        var min=new QueryLookupInput("@min","integer","1");
        var max=new QueryLookupInput("@max","integer","10");
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min with{Type="text"},max}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min with{Value=null},max}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min with{Value="1 OR 1=1"},max}));
        Assert.Throws<ServiceExeption>(()=>ReportParameterQueryInputBinding.Bind(draft,new[]{min,max with{Value="9223372036854775808"}}));
    }
}
