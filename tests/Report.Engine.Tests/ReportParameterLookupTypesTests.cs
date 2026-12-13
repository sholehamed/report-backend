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
    [InlineData("datetime",42,true)]
    [InlineData("datetime",40,false)]
    [InlineData("datetime",43,false)]
    [InlineData("datetime",58,false)]
    [InlineData("datetime",61,false)]
    [InlineData("integer",106,false)]
    [InlineData("identifier",231,false)]
    [InlineData("text",231,true)]
    [InlineData("text",167,true)]
    [InlineData("text",175,false)]
    [InlineData("text",239,false)]
    [InlineData("decimal",106,true)]
    [InlineData("decimal",108,true)]
    [InlineData("decimal",62,false)]
    [InlineData("decimal",60,false)]
    [InlineData("decimal",56,false)]
    [InlineData("boolean",104,true)]
    [InlineData("boolean",56,false)]
    [InlineData("boolean",231,false)]
    public void LookupTypesRequireExactSupportedSqlFamilies(string type,int sqlType,bool compatible)
        =>Assert.Equal(compatible,ReportParameterLookupTypes.Compatible(type,sqlType));

    [Theory]
    [InlineData(167,256,true)]
    [InlineData(175,257,false)]
    [InlineData(231,512,true)]
    [InlineData(239,514,false)]
    [InlineData(231,-1,false)]
    [InlineData(231,3,false)]
    [InlineData(56,4,false)]
    public void DisplayFieldsRequireBoundedText(int sqlType,short bytes,bool expected)
        =>Assert.Equal(expected,ReportParameterLookupTypes.DisplayCompatible(sqlType,bytes));

    [Theory]
    [InlineData(106,28,8,true)]
    [InlineData(108,20,0,true)]
    [InlineData(106,21,0,false)]
    [InlineData(106,29,8,false)]
    [InlineData(106,28,9,false)]
    [InlineData(108,5,6,false)]
    [InlineData(106,0,0,false)]
    [InlineData(62,15,0,false)]
    public void DecimalMetadataMustFitExactTransportDomain(int sqlType,int precision,int scale,bool expected)
        =>Assert.Equal(expected,ReportParameterLookupTypes.CompatibleMetadata("decimal",sqlType,precision,scale));

    [Theory]
    [InlineData(42,0,true)]
    [InlineData(42,7,true)]
    [InlineData(42,8,false)]
    [InlineData(43,7,false)]
    public void DateTimeLookupRequiresExactDateTime2(int sqlType,int scale,bool expected)
        =>Assert.Equal(expected,ReportParameterLookupTypes.CompatibleMetadata("datetime",sqlType,27,scale));

    [Theory]
    [InlineData(167,256,true)]
    [InlineData(167,257,false)]
    [InlineData(231,512,true)]
    [InlineData(231,514,false)]
    [InlineData(231,-1,false)]
    [InlineData(231,3,false)]
    [InlineData(239,512,false)]
    [InlineData(175,256,false)]
    public void TextLookupRequiresBoundedVariableLength(int sqlType,int length,bool expected)
        =>Assert.Equal(expected,ReportParameterLookupTypes.CompatibleMetadata("text",sqlType,0,0,length));

    [Fact]
    public void SearchIsBoundedAndLiteral()
    {
        Assert.Null(ReportParameterLookupTypes.NormalizeSearch(null));
        Assert.Null(ReportParameterLookupTypes.NormalizeSearch("  "));
        Assert.Equal("%_[A]",ReportParameterLookupTypes.NormalizeSearch(" %_[A] "));
        Assert.Throws<Application.Common.Exceptions.ServiceExeption>(()=>ReportParameterLookupTypes.NormalizeSearch(new string('x',129)));
        Assert.Throws<Application.Common.Exceptions.ServiceExeption>(()=>ReportParameterLookupTypes.NormalizeSearch("a\0b"));
    }

    [Fact]
    public void PagingAndSupportedTypesAreExplicit()
    {
        Assert.Equal(50,ReportParameterLookupTypes.PageSize);
        Assert.Equal(10000,ReportParameterLookupTypes.MaxPage);
        Assert.True(ReportParameterLookupTypes.Supported("integer"));
        Assert.True(ReportParameterLookupTypes.Supported("identifier"));
        Assert.True(ReportParameterLookupTypes.Supported("date"));
        Assert.True(ReportParameterLookupTypes.Supported("boolean"));
        Assert.True(ReportParameterLookupTypes.Supported("decimal"));
        Assert.True(ReportParameterLookupTypes.Supported("datetime"));
        Assert.True(ReportParameterLookupTypes.Supported("text"));
        Assert.False(ReportParameterLookupTypes.Supported(null));
    }
}
