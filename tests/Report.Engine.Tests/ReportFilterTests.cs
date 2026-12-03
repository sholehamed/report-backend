using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class ReportFilterTests
{
    [Fact]
    public void RuntimeValuesAreScopedAndFixedGroupCannotBeBypassed()
    {
        var f=Guid.NewGuid();var filter=Guid.NewGuid();
        FilterRule Rule(string value)=>new(Guid.NewGuid(),"rule",null,f,"eq",new(){value},null);
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","or",null,null,null,new(){Rule("A"),Rule("B")}),
            new(){new(filter,f,"Name","text","contains",new())});
        var bindings=new Dictionary<Guid,FilterBinding>{{f,new("[t].[Name]",231)}};
        var args=new List<DapperParam>();
        var sql=ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(filter,new(){"%_' OR 1=1 --"})},args);
        Assert.Contains(" OR ",sql);Assert.Contains(") AND ",sql);Assert.DoesNotContain("1=1",sql);
        Assert.Equal("%~%~_' OR 1=1 --%",args.Last().Value);
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(Guid.NewGuid(),new(){"A"})},new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(doc,new Dictionary<Guid,FilterBinding>(),null,new()));
        Assert.Equal(ReportFilterSql.Write(doc),ReportFilterSql.Write(ReportFilterSql.Read(ReportFilterSql.Write(doc))));
    }
    [Fact]
    public async Task FiltersBeforeAggregationAndDateRangeIncludesLastDay()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #Rows(Gender int,Hired datetime2,IsDeleted bit); INSERT #Rows VALUES(1,'2026-01-01',0),(1,'2026-01-31T18:00:00',0),(1,'2026-02-01',0),(2,'2026-01-02',1);");
        var args=new List<DapperParam>();
        var sql=ReportFilterSql.Predicate(new("[t].[Hired]",42),"between",new[]{"2026-01-01","2026-01-31"},args);
        var p=new DynamicParameters();foreach(var a in args)p.Add(a.Name,a.Value);
        var n=await con.QuerySingleAsync<long>("SELECT COUNT_BIG(*) FROM #Rows t WHERE IsDeleted=0 AND "+sql,p);
        Assert.Equal(2L,n);
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Predicate(new("x",42),"between",new[]{"2026-02-01","2026-01-01"},new()));
    }
}
