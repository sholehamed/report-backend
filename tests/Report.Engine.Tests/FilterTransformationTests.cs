using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class FilterTransformationTests
{
    private static readonly Guid Birth=Guid.NewGuid(),Id=Guid.NewGuid(),Filter=Guid.NewGuid();
    private static List<FieldTransformation> Year()=>new(){new("left",new(){{"length","4"}}),new("toInteger",new())};
    private static FilterRule Rule(string op,List<string> values,List<FieldTransformation>? steps=null)
        =>new(Guid.NewGuid(),"rule",null,Birth,op,values,null,steps);
    private static FilterRule Group(params FilterRule[] rules)=>new(Guid.NewGuid(),"group","and",null,null,null,rules.ToList());
    private static RuntimeFilter Dynamic()=>new(Filter,Birth,"سال","multi","in",new(),Birth,Year());
    private static Dictionary<Guid,FilterBinding> Bindings()=>new(){{Birth,new("[p].[Birth]",231)},{Id,new("[p].[Id]",56)}};
    private static DynamicParameters Params(IEnumerable<DapperParam> args)
    {var p=new DynamicParameters();foreach(var a in args)p.Add(a.Name,a.Value);return p;}

    [Fact]
    public void LegacyJsonAndInactiveRuntimeFilterPreserveExistingSql()
    {
        var b=Bindings();var old=new FilterDocument(Group(Rule("starts",new(){"1373"})),new());
        var json=ReportFilterSql.Write(old);
        Assert.DoesNotContain("transformations",json);
        var restored=ReportFilterSql.Read(json);
        Assert.Null(restored.Root.Children![0].Transformations);
        var a=new List<DapperParam>();var c=new List<DapperParam>();
        var sql=ReportFilterSql.Compile(old,b,null,a);
        Assert.Equal(sql,ReportFilterSql.Compile(old with{Filters=new(){Dynamic()}},b,null,c));
        Assert.Single(c);Assert.Equal(a[0].Value,c[0].Value);
        Assert.Equal(json,ReportFilterSql.Write(restored));
    }

    [Fact]
    public void TransformedPredicatesValidateResultTypesPermissionsAndParameters()
    {
        var doc=new FilterDocument(Group(Rule("gte",new(){"1373"},Year())),new(){Dynamic()});
        var restored=ReportFilterSql.Read(ReportFilterSql.Write(doc));
        Assert.Equal("left",restored.Root.Children![0].Transformations![0].Function);
        Assert.Equal("toInteger",restored.Filters[0].Transformations![1].Function);
        var b=Bindings();var args=new List<DapperParam>();
        var sql=ReportFilterSql.Compile(restored,b,new[]{new RuntimeValue(Filter,new(){"1373","1375"})},args);
        Assert.Contains("TRY_CONVERT(int",sql);Assert.Contains(" AND ",sql);Assert.Contains(" IN (",sql);
        Assert.Equal(5,args.Count);Assert.Equal(5,args.Select(p=>p.Name).Distinct().Count());
        Assert.DoesNotContain("1373",sql);
        Assert.Equal(56,ReportFilterSql.RuntimeBinding(Dynamic(),b,new()).SqlType);
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(restored,new Dictionary<Guid,FilterBinding>(),null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(restored,b,new[]{new RuntimeValue(Filter,new(){"1;--"})},new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group(Rule("contains",new(){"1373"},Year())),new()),b,null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group(Rule("legacy:1",new(){"1373"},Year())),new()),b,null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group() with{Transformations=Year()},new()),b,null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group(),new(){Dynamic() with{Control="text",Operator="contains",LookupLabelFieldGuid=null}}),b,null,new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group(),new(){Dynamic() with{Transformations=new(){new("unknown",new())}}}),b,null,new()));
        var manual=Dynamic() with{LookupLabelFieldGuid=null,Options=new(){new("1373","سال ۱۳۷۳")}};
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(new(Group(),new(){manual}),b,new[]{new RuntimeValue(Filter,new(){"1375"})},new()));
    }

    [Fact]
    public async Task TransformedLookupAndRuntimeFiltersShareValuesAndKeepMandatoryScope()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("""
            CREATE TABLE #P(Id int, Birth nvarchar(32), Org int, Deleted bit);
            INSERT #P VALUES(1,N'1373/12/24',1,0),(2,N'1373/01/01',1,0),(3,N'1375/02/03',1,0),
            (4,N'bad',1,0),(5,NULL,1,0),(6,N'1374/02/03',2,0),(7,N'1380/02/03',1,1),(8,N'1370/02/03',1,0);
            """);
        var doc=new FilterDocument(Group(Rule("gte",new(){"1373"},Year())),new(){Dynamic()});
        var b=Bindings();
        var args=new List<DapperParam>();
        var fixedSql=ReportFilterSql.Compile(doc,b,null,args);
        var projection=ReportLookupSql.Projection(new(Birth,Birth,Year()),id=>b[id],args);
        var p=Params(args);p.Add("lookupSearch",(string?)null,System.Data.DbType.String);p.Add("lookupOffset",0);p.Add("lookupTake",50);
        const string scope=" FROM #P p WHERE p.Org=1 AND p.Deleted=0 AND ";
        var options=(await con.QueryAsync<FilterOption>(ReportLookupSql.Build("SELECT "+projection+scope+fixedSql),p)).ToList();
        Assert.Equal(new[]{"1373","1375"},options.Select(x=>x.Value).ToArray());
        Assert.All(options,o=>Assert.Equal(o.Value,o.Label));
        args.Clear();
        var where=ReportFilterSql.Compile(doc,b,new[]{new RuntimeValue(Filter,new(){options[0].Value})},args);
        var actual=(await con.QueryAsync<int>("SELECT p.Id"+scope+where+" ORDER BY p.Id",Params(args))).ToArray();
        Assert.Equal(new[]{1,2},actual);
        args.Clear();
        var distinctLabel=ReportLookupSql.Projection(new(Birth,Id,Year()),id=>b[id],args);
        Assert.Contains("[p].[Id]",distinctLabel);
        Assert.Single(args);
    }
}
