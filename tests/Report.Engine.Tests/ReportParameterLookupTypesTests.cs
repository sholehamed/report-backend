using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportParameterLookupTypesTests
{
    [Theory]
    [InlineData("integer",48,true)]
    [InlineData("integer",52,true)]
    [InlineData("integer",56,true)]
    [InlineData("integer",127,true)]
    [InlineData("identifier",36,true)]
    [InlineData("date",40,true)]
    [InlineData("date",42,false)]
    [InlineData("integer",106,false)]
    [InlineData("identifier",231,false)]
    [InlineData("text",231,false)]
    [InlineData("decimal",106,false)]
    [InlineData("boolean",104,false)]
    public void LookupTypesRequireExactSupportedSqlFamilies(string type,int sqlType,bool compatible)
        =>Assert.Equal(compatible,ReportParameterLookupTypes.Compatible(type,sqlType));

    [Fact]
    public void PagingAndSupportedTypesAreExplicit()
    {
        Assert.Equal(50,ReportParameterLookupTypes.PageSize);
        Assert.Equal(10000,ReportParameterLookupTypes.MaxPage);
        Assert.True(ReportParameterLookupTypes.Supported("integer"));
        Assert.True(ReportParameterLookupTypes.Supported("identifier"));
        Assert.True(ReportParameterLookupTypes.Supported("date"));
        Assert.False(ReportParameterLookupTypes.Supported("text"));
        Assert.False(ReportParameterLookupTypes.Supported(null));
    }
}
