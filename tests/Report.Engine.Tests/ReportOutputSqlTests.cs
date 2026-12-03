using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class ReportOutputSqlTests
{
    [Fact]
    public void MixedAggregateAndCaseAreParameterizedAndGrouped()
    {
        var args=new List<DapperParam>();
        var dim=ReportOutputSql.Build("e","Level","e_Level","Level",56,new("group",null,new(new[]{new CaseBranch("gte","2","high' --")},"low")),args);
        var sum=ReportOutputSql.Build("e","Amount","e_Amount","Total",56,new("sum",null,null),args);
        var sql=ReportOutputSql.Compose(new[]{dim,sum});
        Assert.Contains("SUM(CAST([e].[Amount] AS decimal(38,0)))",sql.Select);
        Assert.Contains("GROUP BY CASE",sql.GroupBy);
        Assert.DoesNotContain("high' --",sql.Select);
        Assert.Contains(args,p=>Equals(p.Value,"high' --"));
        Assert.Throws<ServiceExeption>(()=>ReportOutputSql.Build("e","Name","e_Name","Name",231,new("sum",null,null),new()));
        Assert.Throws<ServiceExeption>(()=>ReportOutputSql.Compose(new[]{dim,dim}));
    }
    [Fact]
    public async Task SqlServerExecutesGroupedCaseAndAggregatesWithPaging()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);
        await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #Rows(Level int,Amount int,IsDeleted bit); INSERT #Rows VALUES(1,10,0),(1,30,0),(2,7,0),(2,999,1);");
        var args=new List<DapperParam>();
        var columns=new[]{
            ReportOutputSql.Build("e","Level","Bucket","Bucket",56,new("group",null,new(new[]{new CaseBranch("gte","2","high")},"low")),args),
            ReportOutputSql.Build("e","Amount","Total","Total",56,new("sum",null,null),args)
        };
        var sql=ReportOutputSql.Compose(columns);
        args.Add(new("reportOffset",0));args.Add(new("reportPageSize",10));
        var (count,rows)=await new DapperRepository(con).GetReportPageAsync(ReportPagingSql.BuildBatch("SELECT "+sql.Select+" FROM #Rows e WHERE IsDeleted=0 "+sql.GroupBy),args,default);
        Assert.Equal(2,count);Assert.Equal(2,rows.Count);
        var values=rows.Select(r=>(IDictionary<string,object>)r).ToDictionary(r=>(string)r["Bucket"],r=>Convert.ToDecimal(r["Total"]));
        Assert.Equal(40m,values["low"]);Assert.Equal(7m,values["high"]);
    }
}
