using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;
public class AdvancedExpressionTests
{
    static List<FieldTransformation> Year()=>new(){new("left",new(){{"length","4"}}),new("toInteger",new())};
    static List<FieldTransformation> Number()=>new(){new("toInteger",new())};
    static SourceColumn Col(string name,int type,bool pk=false)=>new(){ColumnName=name,SystemTypeId=type,IsPrimaryKey=pk};
    static DynamicParameters Bind(IEnumerable<DapperParam> args){var p=new DynamicParameters();foreach(var a in args)p.Add(a.Name,a.Value);return p;}

    [Fact]
    public void ReversedJoinKeepsTransformationsOnCorrectOperands()
    {
        var c=new JoinCondition("src","Birth","eq","column","dest","Year",null,Year(),Number());
        var json=JoinConditionSql.Write(new[]{c});
        var r=Assert.Single(JoinConditionSql.Read(JoinConditionSql.Reverse(json)));
        Assert.Equal("dest",r.Side);Assert.Equal("src",r.OtherSide);
        Assert.Equal("left",r.Transformations![0].Function);Assert.Equal("toInteger",r.OtherTransformations![0].Function);
        Assert.DoesNotContain("transformations",JoinConditionSql.Write(new[]{c with{Transformations=null,OtherTransformations=null}})!);
        var src=new SqlSourceInfo("Table","dbo","P",new[]{Col("Birth",231)});
        var dest=new SqlSourceInfo("Table","dbo","E",new[]{Col("Year",231)});
        var args=new List<DapperParam>();var sql=Assert.Single(JoinConditionSql.Compile(json,src,dest,"p","e",args));
        Assert.Contains("LEFT([p].[Birth]",sql);Assert.Contains("TRY_CONVERT(int",sql);Assert.Single(args);
        Assert.Throws<ServiceExeption>(()=>JoinConditionSql.Compile(JoinConditionSql.Write(new[]{c with{OtherTransformations=null}}),src,dest,"p","e",new()));
        Assert.Throws<ServiceExeption>(()=>JoinConditionSql.Compile(JoinConditionSql.Write(new[]{c with{Kind="value",OtherSide=null,OtherColumn=null,Values=new(){"1373"}}}),src,dest,"p","e",new()));
    }

    [Fact]
    public async Task TransformedRelatedSelectionAppliesConditionsBeforeTopAndPreservesLeftRows()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("""
            CREATE TABLE #P(Id int,Birth nvarchar(32));
            CREATE TABLE #E(Id int PRIMARY KEY,Person int,Year nvarchar(10),RankText nvarchar(10),Deleted bit);
            INSERT #P VALUES(1,N'1373/12/24'),(2,N'1375/01/01'),(3,NULL);
            INSERT #E VALUES(1,1,N'1373',N'9',0),(2,1,N'1373',N'10',0),(3,1,N'1374',N'100',0),(4,1,N'1373',N'200',1);
            """);
        var src=new SqlSourceInfo("Table","dbo","P",new[]{Col("Id",56),Col("Birth",231)});
        var dest=new SqlSourceInfo("Table","dbo","E",new[]{Col("Id",56,true),Col("Person",56),Col("Year",231),Col("RankText",231),Col("Deleted",104)});
        var join=Guid.NewGuid();var birth=Guid.NewGuid();var year=Guid.NewGuid();var rank=Guid.NewGuid();
        var fields=new Dictionary<Guid,RelatedField>{{birth,new(birth,null,"Birth")},{year,new(year,join,"Year")},{rank,new(rank,join,"RankText")}};
        var selection=new RelatedSelection(1,new(){new(rank,"desc",Number())},new(){new(birth,"eq",year,null,Year(),Number())});
        var args=new List<DapperParam>();
        var joinSql=RelatedSelectionSql.Build("left","#E","p","e","Id","Person",src,dest,new[]{"[e].[Deleted]=0"},selection,fields,null,join,args);
        Assert.Contains("OUTER APPLY",joinSql);Assert.Contains("[e].[Id] ASC",joinSql);
        var actual=(await con.QueryAsync<(int,int?)>("SELECT p.Id,e.Id FROM #P p "+joinSql+" ORDER BY p.Id",Bind(args))).ToArray();
        Assert.Equal(new (int,int?)[]{(1,2),(2,null),(3,null)},actual);
        fields.Remove(year);
        Assert.Throws<ServiceExeption>(()=>RelatedSelectionSql.Build("left","#E","p","e","Id","Person",src,dest,Array.Empty<string>(),selection,fields,null,join,new()));
    }

    [Fact]
    public async Task TransformedFormulaAndCaseUseSameTypedEngine()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Id int,Birth nvarchar(32),Amount nvarchar(20),Cost nvarchar(20)); INSERT #P VALUES(1,N'1373/12/24',N'10',N'2'),(2,N'1373/01/01',N'20',N'4'),(3,N'1375/01/01',N'30',N'0'),(4,N'bad',N'bad',N'0');");
        var id=Guid.NewGuid();var birth=Guid.NewGuid();var amount=Guid.NewGuid();var cost=Guid.NewGuid();
        FilterBinding Field(Guid g)=>g==id?new("[p].[Id]",56):g==birth?new("[p].[Birth]",231):g==amount?new("[p].[Amount]",231):new("[p].[Cost]",231);
        var condition=new FormulaCondition(birth,"eq",new(){"1373"},Year());
        var sum=new OutputColumnDefinition(Guid.NewGuid(),amount,"formula","Sum",null,Formula:new("sumWhere",null,new(){condition},Number()));
        var args=new List<DapperParam>();var metric=ReportFormulaSql.Build(sum,"Sum","Sum",Field,args);
        Assert.Equal(30m,await con.QuerySingleAsync<decimal>("SELECT "+metric.Expression+" FROM #P p",Bind(args)));
        Assert.Empty(ReportOutputVisibility.Select(new[]{sum},new[]{amount}));
        var divide=sum with{Formula=new("divide",cost,null,Number(),Number())};args.Clear();
        var ratio=ReportFormulaSql.Build(divide,"Ratio","Ratio",Field,args);
        Assert.Equal(5m,await con.QuerySingleAsync<decimal>("SELECT "+ratio.Expression+" FROM #P p WHERE Id=1",Bind(args)));
        Assert.Null(await con.QuerySingleAsync<decimal?>("SELECT "+ratio.Expression+" FROM #P p WHERE Id=3",Bind(args)));
        var c=new OutputColumnDefinition(Guid.NewGuid(),birth,"group","Group",new(new[]{new CaseBranch("eq","1373","A")},"B"),Transformations:Year());
        args.Clear();var dimension=ReportOutputSql.BuildDefinition(c,"p","Birth","grp","Group",231,Field,args);
        var count=ReportOutputSql.Build("p","Id","total","Total",56,new("count",null,null),args);
        var parts=ReportOutputSql.Compose(new[]{dimension,count});
        var rows=(await con.QueryAsync<(string,long)>("SELECT "+parts.Select+" FROM #P p "+parts.GroupBy+" ORDER BY [grp]",Bind(args))).ToArray();
        Assert.Equal(new (string,long)[]{("A",2),("B",2)},rows);
    }

    [Fact]
    public async Task CombinedTransformedReportHasIdenticalPreviewExportAndChartRows()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("""
            CREATE TABLE #P(Id int,Birth nvarchar(32),Org int,Deleted bit);
            CREATE TABLE #E(Id int PRIMARY KEY,Person int,RankText nvarchar(20),Deleted bit);
            INSERT #P VALUES(1,N'1373/12/24',1,0),(2,N'1373/01/01',1,0),(3,N'1375/02/03',1,0),
            (4,N'1373/02/02',2,0),(5,N'1375/05/01',1,1),(6,N'bad',1,0),(7,N'1380/02/03',1,0);
            INSERT #E VALUES(1,1,N'9',0),(2,1,N'10',0),(3,1,N'200',1),(4,3,N'20',0),(5,4,N'30',0);
            """);
        var id=Guid.NewGuid();var birth=Guid.NewGuid();var rank=Guid.NewGuid();var join=Guid.NewGuid();var runtime=Guid.NewGuid();
        var args=new List<DapperParam>();
        var year=new OutputColumnDefinition(Guid.NewGuid(),birth,"group","سال",null,SortDirection:"desc",SortPriority:1,Transformations:Year());
        var count=new OutputColumnDefinition(Guid.NewGuid(),id,"countDistinct","تعداد",null);
        var total=new OutputColumnDefinition(Guid.NewGuid(),rank,"sum","مجموع",null,Transformations:Number());
        var definitions=new[]{year,count,total};
        var bindings=new Dictionary<Guid,FilterBinding>{{id,new("[p].[Id]",56)},{birth,new("[p].[Birth]",231)},{rank,new("[e].[RankText]",231)}};
        FilterBinding Field(Guid g)=>bindings[g];
        var cols=new[]{
            ReportOutputSql.BuildDefinition(year,"p","Birth","Year","Year",231,Field,args),
            ReportOutputSql.BuildDefinition(count,"p","Id","Count","Count",56,Field,args),
            ReportOutputSql.BuildDefinition(total,"e","RankText","Total","Total",231,Field,args)};
        var parts=ReportOutputSql.Compose(cols);
        var src=new SqlSourceInfo("Table","dbo","P",new[]{Col("Id",56),Col("Birth",231)});
        var dest=new SqlSourceInfo("Table","dbo","E",new[]{Col("Id",56,true),Col("Person",56),Col("RankText",231),Col("Deleted",104)});
        var fields=new Dictionary<Guid,RelatedField>{{rank,new(rank,join,"RankText")}};
        var selection=new RelatedSelection(1,new(){new(rank,"desc",Number())},new());
        var joinSql=RelatedSelectionSql.Build("left","#E","p","e","Id","Person",src,dest,new[]{"[e].[Deleted]=0"},selection,fields,null,join,args);
        var filterDoc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),
            new(){new(runtime,birth,"سال","range","between",new(),Transformations:Year())});
        var predicate=ReportFilterSql.Compile(filterDoc,bindings,new[]{new RuntimeValue(runtime,new(){"1373","1375"})},args);
        var rules=ReportResultRules.Compile(definitions,cols,args);
        var sql="SELECT "+parts.Select+" FROM #P p "+joinSql+" WHERE p.Org=1 AND p.Deleted=0 AND "+predicate+" "+parts.GroupBy;
        var config=cols.Select((c,i)=>new TableConfig{Name=c.Alias,PersianName=c.Label,OutputGuid=definitions[i].Guid,IsNumeric=c.IsNumeric}).ToList();
        var expected=new (int Year,long Count,decimal Total)[]{(1375,1,20),(1373,2,10)};
        var exported=(await con.QueryAsync<(int,long,decimal)>(ReportExportService.BuildSql(sql,config,sort:rules.Sort),Bind(args))).ToArray();
        Assert.Equal(expected,exported);
        var chart=(await con.QueryAsync<(int,long,decimal)>(ChartDocument.BuildSql(sql,config,rules.Sort),Bind(args))).ToArray();
        Assert.Equal(expected,chart);
        var pageArgs=args.ToList();pageArgs.Add(new("reportOffset",0));pageArgs.Add(new("reportPageSize",10));
        var (rowCount,rows)=await new DapperRepository(con).GetReportPageAsync(ReportPagingSql.BuildBatch(sql,rules.Sort),pageArgs,default);
        Assert.Equal(2,rowCount);
        var actual=rows.Select(r=>(IDictionary<string,object>)r).Select(r=>(Convert.ToInt32(r["Year"]),Convert.ToInt64(r["Count"]),Convert.ToDecimal(r["Total"]))).ToArray();
        Assert.Equal(expected,actual);
        Assert.Equal(args.Count,args.Select(a=>a.Name).Distinct().Count());
    }
}
