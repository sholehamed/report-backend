using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class ReportFormulaTests
{
    static OutputColumnDefinition Def(Guid id,ReportFormula f)=>new(Guid.NewGuid(),id,"formula","محاسبه",null,Formula:f);
    [Fact]
    public void DependenciesAreAllRequiredAndOperatorsAreValidated()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();
        var c=Def(a,new("countWhere",null,new(){new(b,"eq",new(){"1"})}));
        Assert.Empty(ReportOutputVisibility.Select(new[]{c},new[]{a}));
        Assert.Single(ReportOutputVisibility.Select(new[]{c},new[]{a,b}));
        Assert.Throws<ServiceExeption>(()=>ReportFormulaSql.Validate(c with{Formula=new("raw SQL",null,null)}));
        Assert.Throws<ServiceExeption>(()=>ReportFormulaSql.Build(Def(a,new("divide",b,null)),"x","x",_=>new("[p].[Name]",231),new()));
        var args=new List<DapperParam>();
        var expr=ReportFormulaSql.Build(c,"x","x",id=>new(id==a?"[p].[Id]":"[p].[Active]",56),args);
        Assert.True(expr.Aggregate);Assert.True(expr.IsNumeric);Assert.Contains("COUNT_BIG(CASE WHEN",expr.Expression);Assert.Single(args);
    }
    [Fact]
    public async Task ConditionalMetricsAndRatiosExecuteInSqlServer()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Id int,Amount int,Cost int,Active int); INSERT #P VALUES(1,10,5,1),(2,20,5,1),(3,30,0,0),(NULL,0,0,1);");
        var id=Guid.NewGuid();var amount=Guid.NewGuid();var cost=Guid.NewGuid();var active=Guid.NewGuid();
        FilterBinding Bind(Guid f)=>new(f==id?"[p].[Id]":f==amount?"[p].[Amount]":f==cost?"[p].[Cost]":"[p].[Active]",56);
        List<FormulaCondition> conditions=new(){new(active,"eq",new(){"1"})};
        var args=new List<DapperParam>();
        var cols=new[]{ReportFormulaSql.Build(Def(id,new("countWhere",null,conditions)),"Count","count",Bind,args),
          ReportFormulaSql.Build(Def(amount,new("sumWhere",null,conditions)),"Sum","sum",Bind,args),
          ReportFormulaSql.Build(Def(id,new("percentWhere",null,conditions)),"Percent","percent",Bind,args),
          ReportFormulaSql.Build(Def(amount,new("ratio",cost,null)),"Ratio","ratio",Bind,args)};
        var parts=ReportOutputSql.Compose(cols);var p=new DynamicParameters();foreach(var arg in args)p.Add(arg.Name,arg.Value);
        var row=await con.QuerySingleAsync("SELECT "+parts.Select+" FROM #P p",p);
        var values=(IDictionary<string,object>)row;
        Assert.Equal(2L,values["Count"]);Assert.Equal(30m,values["Sum"]);
        Assert.InRange(Convert.ToDecimal(values["Percent"]),66.66m,66.68m);Assert.Equal(6m,values["Ratio"]);
        var divide=ReportFormulaSql.Build(Def(amount,new("divide",cost,null)),"x","x",Bind,new());
        Assert.Null(await con.QuerySingleAsync<decimal?>("SELECT "+divide.Expression+" FROM #P p WHERE Id=3"));
    }
}
