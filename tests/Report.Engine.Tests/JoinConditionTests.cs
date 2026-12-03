using Application.Core.Report_core.Queries;
using Application.Core.TableRelation_core.Queries;
using Application.Common.Interfaces;
using Application.Common.Exceptions;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class JoinConditionTests
{
    static SqlSourceInfo Source(params string[] names)=>new("Table","dbo","Test",names.Select(n=>new SourceColumn{ColumnName=n,SystemTypeId=56}).ToList());
    [Fact]
    public void ReversalPreservesConstantSideAndCompositeKey()
    {
        var json=JoinConditionSql.Write(new List<JoinCondition>{new("dest","Kind","eq","value",null,null,new(){"10"}),new("src","Org","eq","column","dest","Org",null)});
        var args=new List<DapperParam>();
        var reversed=JoinConditionSql.Compile(JoinConditionSql.Reverse(json),Source("Kind","Org"),Source("Org"),"lookup","staff",args);
        Assert.Equal("[lookup].[Kind] = @runtimeFilter0",reversed[0]);Assert.Equal("[staff].[Org] = [lookup].[Org]",reversed[1]);
        Assert.Equal(10m,args[0].Value);
        Assert.Equal(json,JoinConditionSql.Reverse(JoinConditionSql.Reverse(json)));
        var a=Guid.NewGuid();var b=Guid.NewGuid();var edge=new RelationEdge(Guid.NewGuid(),a,b,"Dore","SabetID",json);
        var anchor=new[]{new RelationAnchor(Guid.Empty,a,"staff",1)};var report=Guid.NewGuid();
        Assert.NotEqual(Assert.Single(RelationGraph.Find(anchor,new[]{edge},b)).Hash(report),Assert.Single(RelationGraph.Find(anchor,new[]{edge with{ConditionsJson=null}},b)).Hash(report));
        Assert.Throws<ServiceExeption>(()=>JoinConditionSql.Compile(json,Source("Org"),Source("Missing"),"a","b",new()));
    }
    [Fact]
    public async Task LookupDiscriminatorPreventsDuplicateRows()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #Staff(Dore int,Org int); CREATE TABLE #Lookup(SabetID int,Kind int,Org int); INSERT #Staff VALUES(1,1),(2,1); INSERT #Lookup VALUES(1,10,1),(1,20,1),(1,10,2),(2,10,1),(2,20,1);");
        var json=JoinConditionSql.Write(new List<JoinCondition>{new("dest","Kind","eq","value",null,null,new(){"10"}),new("src","Org","eq","column","dest","Org",null)});
        var args=new List<DapperParam>();var conditions=JoinConditionSql.Compile(json,Source("Dore","Org"),Source("SabetID","Kind","Org"),"p","s",args);
        var parameters=new DynamicParameters();foreach(var arg in args)parameters.Add(arg.Name,arg.Value);
        var sql="SELECT COUNT_BIG(*) FROM #Staff p JOIN #Lookup s ON p.Dore=s.SabetID";
        Assert.Equal(5L,await con.QuerySingleAsync<long>(sql));
        Assert.Equal(2L,await con.QuerySingleAsync<long>(sql+" AND "+string.Join(" AND ",conditions),parameters));
    }
}
