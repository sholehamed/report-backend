using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class CustomQueryDraftTests
{
    private static CustomQueryParameter P(string name)=>new(name,"پارامتر","integer",true,"user");
    private static CustomQueryDraft Draft(string sql,params CustomQueryParameter[] parameters)
        =>new(1,Guid.NewGuid(),"گزارش",sql,parameters);

    [Fact]
    public void ReadsNestedReferencesAndParametersButNotCommentsOrStrings()
    {
        var result=CustomQueryDraftAnalyzer.Analyze(Draft("""
            WITH c AS (SELECT Id FROM dbo.Labs WHERE Id >= @Min)
            SELECT Id, '@ignored' AS Caption FROM c
            UNION ALL SELECT Id, 'text' FROM dbo.Results WHERE Id = @MIN
            -- @not_a_parameter
            """,P("@min")));
        Assert.True(result.StructurallyValid);
        Assert.Empty(result.Diagnostics);
        Assert.Single(result.UsedParameters);
        Assert.Contains(new QueryObjectReference("dbo","Labs"),result.References);
        Assert.Contains(new QueryObjectReference("dbo","Results"),result.References);
        Assert.Contains(new QueryObjectReference(null,"c"),result.References);
        Assert.False(result.ExecutionAllowed);
    }

    [Theory]
    [InlineData("SELECT 1; SELECT 2","single_select_required")]
    [InlineData("SELECT 1\nGO\nSELECT 2","single_select_required")]
    [InlineData("DELETE FROM dbo.Labs","single_select_required")]
    [InlineData("CREATE TABLE dbo.NewTable(Id int)","single_select_required")]
    [InlineData("EXEC dbo.ProcedureName","single_select_required")]
    [InlineData("SELECT Id INTO dbo.Copy FROM dbo.Labs","select_into")]
    [InlineData("SELECT @p = Id FROM dbo.Labs","variable_assignment")]
    [InlineData("SELECT Id FROM OtherDb.dbo.Labs","cross_catalog_reference")]
    [InlineData("SELECT Id FROM Remote.OtherDb.dbo.Labs","cross_catalog_reference")]
    [InlineData("SELECT Id FROM #Labs","temporary_source")]
    [InlineData("SELECT @@VERSION","global_variable")]
    [InlineData("SELECT * FROM OPENQUERY(Remote, 'SELECT 1')","external_source")]
    [InlineData("SELECT * FROM OPENROWSET(BULK 'file.txt', SINGLE_CLOB) AS f","external_source")]
    [InlineData("SELECT FROM","sql_syntax")]
    public void RejectsUnsupportedDraftsWithoutPermittingExecution(string sql,string code)
    {
        var result=CustomQueryDraftAnalyzer.Analyze(Draft(sql));
        Assert.False(result.StructurallyValid);
        Assert.False(result.ExecutionAllowed);
        Assert.Contains(result.Diagnostics,d=>d.Code==code);
    }

    [Fact]
    public void RequiresExactTypedParameterDeclarations()
    {
        var missing=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT @p"));
        Assert.Contains(missing.Diagnostics,d=>d.Code=="undeclared_parameter");
        var duplicate=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT @p",P("@p"),P("@P")));
        Assert.Contains(duplicate.Diagnostics,d=>d.Code=="duplicate_parameter");
        var unused=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT 1",P("@p")));
        Assert.Contains(unused.Diagnostics,d=>d.Code=="unused_parameter");
        var invalid=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT @p",P("@p") with{Type="sql_variant"}));
        Assert.Contains(invalid.Diagnostics,d=>d.Code=="invalid_parameter");
        Assert.All(new[]{missing,duplicate,unused,invalid},r=>Assert.False(r.ExecutionAllowed));
    }

    [Fact]
    public void ValidDraftIsNeverExecutableAndLengthIsBounded()
    {
        var good=CustomQueryDraftAnalyzer.Analyze(Draft("SELECT @p",P("@p") with{Source="system"}));
        Assert.True(good.StructurallyValid);
        Assert.False(good.ExecutionAllowed);
        var big=CustomQueryDraftAnalyzer.Analyze(Draft(new string('x',CustomQueryDraftAnalyzer.MaxSqlLength+1)));
        Assert.Contains(big.Diagnostics,d=>d.Code=="invalid_sql_length");
        Assert.False(big.ExecutionAllowed);
    }
}
