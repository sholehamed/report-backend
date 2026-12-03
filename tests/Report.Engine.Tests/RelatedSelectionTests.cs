using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class RelatedSelectionTests
{
    private static SourceColumn Col(string name,int type,bool pk=false)=>new(){ColumnName=name,SystemTypeId=type,IsPrimaryKey=pk};
    private static readonly SqlSourceInfo Person=new("Table","dbo","P",new[]{Col("Id",56),Col("Org",56)});
    private static readonly SqlSourceInfo Appointment=new("Table","dbo","E",new[]{Col("Id",56,true),Col("Person",56),Col("Org",56),Col("Deleted",104),Col("Kind",231),Col("Ended",42),Col("Started",42),Col("Post",56)});
    private readonly Guid join=Guid.NewGuid();
    private readonly Guid orgP=Guid.NewGuid(),orgE=Guid.NewGuid(),kind=Guid.NewGuid(),ended=Guid.NewGuid(),started=Guid.NewGuid();
    private Dictionary<Guid,RelatedField> Fields()=>new()
    {
        {orgP,new(orgP,null,"Org")},{orgE,new(orgE,join,"Org")},{kind,new(kind,join,"Kind")},
        {ended,new(ended,join,"Ended")},{started,new(started,join,"Started")}
    };
    private RelatedSelection Selection()=>new(1,new(){new(started,"desc")},new(){new(orgP,"eq",orgE,null),
        new(kind,"eq",null,new(){"NN1050000000960"}),new(ended,"isNull",null,new())});
    private string Build(string mode,RelatedSelection? selection,List<DapperParam> args,Dictionary<Guid,RelatedField>? fields=null)=>
        RelatedSelectionSql.Build(mode,"#E","p","e","Id","Person",Person,Appointment,new[]{"[e].[Deleted] = 0"},selection,fields??Fields(),null,join,args);

    [Fact]
    public void SelectionIsBoundedParameterizedAndScopedToRelation()
    {
        var args=new List<DapperParam>();var selection=Selection();var sql=Build("left",selection,args);
        Assert.StartsWith("OUTER APPLY (SELECT TOP (1)",sql);
        Assert.Contains("[e].[Deleted] = 0",sql);Assert.Contains("[p].[Org] = [e].[Org]",sql);
        Assert.Contains("[e].[Ended] IS NULL",sql);
        Assert.Contains("ORDER BY [e].[Started] DESC, [e].[Id] ASC",sql);
        Assert.DoesNotContain("NN1050000000960",sql);Assert.Single(args);Assert.Equal("NN1050000000960",args[0].Value);
        Assert.StartsWith("CROSS APPLY",Build("inner",selection,new()));
        Assert.StartsWith("LEFT JOIN",Build("left",null,new()));
        Assert.StartsWith("LEFT JOIN",Build("left",selection with{Limit=null,Sort=new()},new()));
        Assert.Throws<ServiceExeption>(()=>Build("left",selection with{Limit=0},new()));
        Assert.Throws<ServiceExeption>(()=>Build("left",selection with{Limit=1001},new()));
        Assert.Throws<ServiceExeption>(()=>Build("left",selection with{Sort=new()},new()));
        Assert.Throws<ServiceExeption>(()=>Build("left",selection with{Sort=new(){new(orgP,"desc")}},new()));
        Assert.Throws<ServiceExeption>(()=>Build("left",selection with{Sort=new(){new(started,"DESC; DROP TABLE x")}},new()));
        var fields=Fields();fields.Remove(kind);
        Assert.Throws<ServiceExeption>(()=>Build("left",selection,new(),fields));
        var unrelated=Fields();unrelated[kind]=new(kind,Guid.NewGuid(),"Kind");
        Assert.Throws<ServiceExeption>(()=>Build("left",selection,new(),unrelated));
        var restored=DesignerSettingsDocument.Read(DesignerSettingsDocument.Write(new(new(),new(),RelatedSelections:new(){{join,selection}})));
        Assert.Equal(1,restored.RelatedSelections![join].Limit);
        Assert.Null(DesignerSettingsDocument.Read("{\"positions\":{},\"joinModes\":{}}").RelatedSelections);
    }

    [Fact]
    public async Task LatestEligibleAppointmentMatchesHandwrittenSqlAndAllowsDownstreamJoin()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("""
            CREATE TABLE #P(Id int,Org int,Deleted bit NULL,Ended datetime2 NULL);
            CREATE TABLE #E(Id int PRIMARY KEY,Person int,Org int,Deleted bit,Kind nvarchar(32),Ended datetime2 NULL,Started datetime2,Post int);
            CREATE TABLE #Post(Id int,Deleted bit,Title nvarchar(20));
            INSERT #P VALUES(1,1,0,NULL),(2,1,NULL,NULL),(3,2,0,NULL),(4,1,1,NULL),(5,1,0,'2026-01-01');
            INSERT #Post VALUES(10,0,'active'),(20,1,'deleted');
            INSERT #E VALUES
            (10,1,1,0,'NN1050000000960',NULL,'2026-01-01',10),
            (11,1,1,0,'NN1050000000960',NULL,'2026-02-01',10),
            (12,1,1,0,'NN1050000000960',NULL,'2026-02-01',20),
            (13,1,2,0,'NN1050000000960',NULL,'2026-03-01',10),
            (14,1,1,1,'NN1050000000960',NULL,'2026-04-01',10),
            (15,1,1,0,'OTHER',NULL,'2026-05-01',10),
            (16,1,1,0,'NN1050000000960','2026-06-02','2026-06-01',10),
            (17,3,2,0,'NN1050000000960',NULL,'2026-01-01',20);
            """);
        const string prefix="SELECT p.Id AS Person,e.Id AS Appointment,post.Title FROM #P p ";
        const string suffix=" LEFT JOIN #Post post ON e.Post=post.Id AND post.Deleted=0 WHERE ISNULL(p.Deleted,0)=0 AND p.Ended IS NULL ORDER BY p.Id,e.Id";
        var args=new List<DapperParam>();var sql=Build("left",Selection(),args);
        var parameters=new DynamicParameters();foreach(var arg in args)parameters.Add(arg.Name,arg.Value);
        var actual=(await con.QueryAsync<(int Person,int? Appointment,string? Title)>(prefix+sql+suffix,parameters)).ToList();
        var expected=(await con.QueryAsync<(int Person,int? Appointment,string? Title)>(prefix+
            "OUTER APPLY (SELECT TOP 1 * FROM #E e WHERE e.Person=p.Id AND e.Org=p.Org AND e.Deleted=0 AND e.Kind='NN1050000000960' AND e.Ended IS NULL ORDER BY e.Started DESC,e.Id ASC) e"+suffix)).ToList();
        Assert.Equal(expected,actual);Assert.Equal(3,actual.Count);Assert.Equal((1,(int?)11,"active"),actual[0]);Assert.Null(actual[1].Appointment);Assert.Equal(17,actual[2].Appointment);Assert.Null(actual[2].Title);
        args.Clear();var cross=Build("inner",Selection(),args);parameters=new();foreach(var arg in args)parameters.Add(arg.Name,arg.Value);
        var required=(await con.QueryAsync<(int Person,int? Appointment,string? Title)>(prefix+cross+suffix,parameters)).ToList();Assert.Equal(2,required.Count);
        args.Clear();var top2=Build("left",Selection() with{Limit=2},args);parameters=new();foreach(var arg in args)parameters.Add(arg.Name,arg.Value);
        var two=(await con.QueryAsync<(int Person,int? Appointment,string? Title)>(prefix+top2+suffix,parameters)).ToList();Assert.Equal(4,two.Count);
    }
}
