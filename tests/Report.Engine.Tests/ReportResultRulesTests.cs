using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class ReportResultRulesTests
{
    private static OutputColumnDefinition Def(string mode,string? direction=null,int? priority=null,List<AggregateCondition>? conditions=null)
        =>new(Guid.NewGuid(),Guid.NewGuid(),mode,"عنوان",null,direction,priority,conditions);
    [Fact]
    public void CompilesTypedAggregateConditionsAndIndependentSortPriority()
    {
        var group=Def("group","asc",2);var count=Def("countRows","desc",1,new(){new("gt",new(){"10"})});
        var args=new List<DapperParam>();
        var cols=new[]{ReportOutputSql.Build("p","Department","department","واحد",231,new("group",null,null),args),
            ReportOutputSql.Build("p","Name","total","تعداد",231,new("countRows",null,null),args)};
        var rules=ReportResultRules.Compile(new[]{group,count},cols,args);
        Assert.Equal("HAVING COUNT_BIG(*) > @runtimeFilter0",rules.Having);
        Assert.Equal(10m,args[0].Value);
        Assert.Equal("[r].[total] DESC, [r].[department] ASC",ReportResultRules.OrderBy(rules.Sort,"r"));
        Assert.Throws<ServiceExeption>(()=>ReportResultRules.GuardHiddenConditions(new[]{group,count},new[]{group}));
        Assert.Throws<ServiceExeption>(()=>ReportResultRules.Compile(new[]{group,count with{SortPriority=2}},cols,new()));
        Assert.Throws<ServiceExeption>(()=>ReportResultRules.Compile(new[]{group,count with{AggregateConditions=new(){new("gt",new(){"0; DROP TABLE x"})}}},cols,new()));
        Assert.Throws<ServiceExeption>(()=>ReportResultRules.Compile(new[]{group with{AggregateConditions=count.AggregateConditions},count},cols,new()));
    }
    [Fact]
    public async Task GridAndAllExportQueriesUseHavingAndSort()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Department nvarchar(10)); INSERT #P VALUES(N'A'),(N'A'),(N'B'),(N'B'),(N'B'),(N'C'),(N'D'),(N'D');");
        var defs=new[]{Def("group","asc",2),Def("countRows","desc",1,new(){new("gte",new(){"2"})})};
        var args=new List<DapperParam>();var cols=new[]{ReportOutputSql.Build("p","Department","department","واحد",231,new("group",null,null),args),ReportOutputSql.Build("p","Department","total","تعداد",231,new("countRows",null,null),args)};
        var parts=ReportOutputSql.Compose(cols);var rules=ReportResultRules.Compile(defs,cols,args);
        var sql="SELECT "+parts.Select+" FROM #P p "+parts.GroupBy+" "+rules.Having;
        var parameters=new DynamicParameters();foreach(var a in args)parameters.Add(a.Name,a.Value);parameters.Add("reportOffset",0);parameters.Add("reportPageSize",2);parameters.Add("exportLimit",100);
        var config=new[]{new TableConfig{Name="department"},new TableConfig{Name="total"}};
        using(var batch=await con.QueryMultipleAsync(ReportPagingSql.BuildBatch(sql,rules.Sort),parameters))
        {
            Assert.Equal(3,await batch.ReadSingleAsync<int>());
            Assert.Equal(new[]{"B","A"},(await batch.ReadAsync()).Select(r=>(string)((IDictionary<string,object>)r)["department"]).ToArray());
        }
        var rows=await con.QueryAsync<string>(ReportExportService.BuildSql(sql,config,sort:rules.Sort),parameters);
        Assert.Equal(new[]{"B","A","D"},rows.ToArray());
        var pdf=await con.QueryAsync<string>(ReportExportService.BuildSql(sql,config,true,rules.Sort),parameters);
        Assert.Equal(new[]{"B","A","D"},pdf.ToArray());
        var chart=await con.QueryAsync<string>(ChartDocument.BuildSql(sql,new[]{config[0]},rules.Sort),parameters);
        Assert.Equal(new[]{"B","A","D"},chart.ToArray());
    }
}
