using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class LookupParameterOriginTests
{
    private static CustomQueryDraft Draft(string sql,string type="integer",string source="user")
        =>new(1,Guid.NewGuid(),"گزارش",sql,new[]{new CustomQueryParameter("@p","پارامتر",type,true,source)});
    [Theory]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId = @p")]
    [InlineData("SELECT [ParentId] FROM [dbo].[Child] WHERE [ParentId] = @P")]
    public void FindsDirectEquality(string sql)
        =>Assert.Equal(new LookupParameterOrigin("dbo","Child","ParentId"),LookupParameterOrigin.Find(Draft(sql),"@p"));

    [Theory]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId >= @p")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId = @p AND OtherId = @p")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId = @p OR OtherId = @p")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE @p = ParentId")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId = @p + 1")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId = @p AND OtherId = 1")]
    [InlineData("SELECT c.ParentId FROM dbo.Child c WHERE c.ParentId = @p")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId IN (SELECT Id FROM dbo.Parent WHERE Id=@p)")]
    [InlineData("SELECT ParentId FROM dbo.Child WHERE ParentId=@p UNION ALL SELECT ParentId FROM dbo.Child")]
    [InlineData("WITH c AS (SELECT ParentId FROM dbo.Child) SELECT ParentId FROM c WHERE ParentId=@p")]
    [InlineData("SELECT @p AS Sample, ParentId FROM dbo.Child WHERE ParentId=@p")]
    public void RejectsUnsupportedOrAmbiguousLineage(string sql)
        =>Assert.Null(LookupParameterOrigin.Find(Draft(sql),"@p"));

    [Fact]
    public void IgnoresNonUserOrUnsupportedTypesAndUnknownNames()
    {
        const string sql="SELECT ParentId FROM dbo.Child WHERE ParentId=@p";
        Assert.Null(LookupParameterOrigin.Find(Draft(sql,"text"),"@p"));
        Assert.Null(LookupParameterOrigin.Find(Draft(sql,"identifier","system"),"@p"));
        Assert.Null(LookupParameterOrigin.Find(Draft(sql),"@other"));
    }
}
