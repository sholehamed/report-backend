using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class ReportLookupTests
{
    [Fact]
    public void DynamicOptionsRequireBothFieldsAndTypedValues()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var id=Guid.NewGuid();
        var filter=new RuntimeFilter(id,a,"واحد","multi","in",new(),b);
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),new(){filter});
        var bindings=new Dictionary<Guid,FilterBinding>{{a,new("[p].[Id]",56)},{b,new("[p].[Name]",231)}};
        Assert.Contains(b,ReportFilterSql.FieldIds(doc));
        var args=new List<DapperParam>();
        Assert.Contains(" IN (",ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(id,new(){"1","2"})},args));
        Assert.Equal(2,args.Count);
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(doc,new Dictionary<Guid,FilterBinding>{{a,bindings[a]}},null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(id,new(){"1; DROP TABLE x"})},new()));
        Assert.Equal("%a~%~_~[~~%",ReportLookupSql.SearchPattern("a%_[~"));
    }
    [Fact]
    public async Task ScopedLookupDeduplicatesAndPagesWithoutLeakingOtherOrganizations()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Id int,Org int,Deleted bit,Kind int,Name nvarchar(100)); INSERT #P VALUES(1,1,0,10,N'Alpha'),(1,1,0,10,N'Alpha'),(2,1,0,10,N'Beta'),(3,2,0,10,N'Secret'),(4,1,1,10,N'Deleted'),(5,1,0,20,N'Wrong kind');");
        var projection=ReportLookupSql.Projection(new("[p].[Id]",56),new("[p].[Name]",231));
        var sql=ReportLookupSql.Build("SELECT "+projection+" FROM #P p WHERE p.Org=@org AND p.Deleted=0 AND p.Kind=10");
        var result=await con.QueryAsync<FilterOption>(sql,new{org=1,lookupSearch=(string?)null,lookupOffset=0,lookupTake=50});
        Assert.Equal(new[]{"1","2"},result.Select(x=>x.Value).ToArray());
        var second=await con.QueryAsync<FilterOption>(sql,new{org=1,lookupSearch=(string?)null,lookupOffset=1,lookupTake=1});
        Assert.Equal("Beta",Assert.Single(second).Label);
        var search=await con.QueryAsync<FilterOption>(sql,new{org=1,lookupSearch=ReportLookupSql.SearchPattern("Al"),lookupOffset=0,lookupTake=50});
        Assert.Equal("1",Assert.Single(search).Value);
    }
}
