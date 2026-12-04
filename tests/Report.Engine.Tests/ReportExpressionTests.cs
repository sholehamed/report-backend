using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class ReportExpressionTests
{
    private static readonly FilterBinding Birth=new("[p].[Birth]",231);
    private static FieldTransformation Step(string function,params (string Name,string Value)[] args)
        =>new(function,args.ToDictionary(x=>x.Name,x=>x.Value));
    private static FieldTransformation Left(string length="4")=>Step("left",("length",length));
    private static List<FieldTransformation> BirthYear()=>new(){Step("trim"),Left(),Step("toInteger")};

    [Fact]
    public void EmptyTransformationsAreIdentityAndDoNotChangeLegacyParameters()
    {
        var parameters=new List<DapperParam>{new("existing",42)};
        Assert.Same(Birth,ReportExpressionSql.Apply(Birth,null,parameters));
        Assert.Same(Birth,ReportExpressionSql.Apply(Birth,new List<FieldTransformation>(),parameters));
        Assert.Single(parameters);
        var field=Guid.NewGuid();
        Assert.Same(Birth,ReportExpressionSql.Compile(new(field,null),new Dictionary<Guid,FilterBinding>{{field,Birth}},parameters));
    }

    [Fact]
    public void ChainsAreTypedAndReusableByExistingFilterCompiler()
    {
        var parameters=new List<DapperParam>{new("existing",42)};
        var result=ReportExpressionSql.Apply(Birth,BirthYear(),parameters);
        Assert.Equal(56,result.SqlType);
        Assert.Equal("TRY_CONVERT(int, NULLIF(LTRIM(RTRIM(LEFT(LTRIM(RTRIM([p].[Birth])), @reportExpr1))), N''))",result.Sql);
        Assert.Equal(4,parameters[1].Value);
        Assert.Equal(result.Sql+" >= @runtimeFilter2",ReportFilterSql.Predicate(result,"gte",new[]{"1373"},parameters));
        Assert.Equal(1373m,parameters[2].Value);
    }

    [Theory]
    [InlineData("left",231)]
    [InlineData("right",231)]
    [InlineData("substring",231)]
    [InlineData("trim",231)]
    [InlineData("upper",231)]
    [InlineData("lower",231)]
    [InlineData("length",127)]
    [InlineData("replace",231)]
    [InlineData("coalesce",231)]
    [InlineData("nullIf",231)]
    [InlineData("toInteger",56)]
    [InlineData("toDecimal",106)]
    public void AllSupportedTextFunctionsHaveKnownResultTypes(string function,int type)
    {
        var step=function switch
        {
            "left" or "right"=>Step(function,("length","4")),
            "substring"=>Step(function,("start","6"),("length","2")),
            "replace"=>Step(function,("search","/"),("replacement","-")),
            "coalesce" or "nullIf"=>Step(function,("value","unknown")),
            _=>Step(function)
        };
        Assert.Equal(type,ReportExpressionSql.Apply(Birth,new[]{step},new()).SqlType);
    }

    [Fact]
    public void RejectsUnknownFunctionsWrongArgumentsAndIncompatibleTypesAtomically()
    {
        var args=new List<DapperParam>{new("existing",42)};
        foreach(var steps in new[]{
            new[]{Left(),Step("left); DROP TABLE X;--")},
            new[]{Left("0")},new[]{Left("-1")},new[]{Left("4001")},new[]{Left("4);--")},
            new[]{Step("left")},new[]{Step("left",("length","4"),("extra","x"))},
            new[]{Step("substring",("start","0"),("length","2"))},
            new[]{Step("replace",("search",""),("replacement","x"))},
            new[]{Step("replace",("search","x"),("replacement",new string('x',257)))},
            new[]{Step("year")},new[]{Step("toInteger"),Left()},
            Enumerable.Repeat(Left(),ReportExpressionSql.MaxSteps+1).ToArray(),
            new[]{new FieldTransformation("left",null!)},new FieldTransformation[]{null!}
        })
        {
            Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(Birth,steps,args));
            Assert.Single(args);
        }
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(new("x",36),new[]{Step("toInteger")},args));
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(new("x",56),new[]{Left()},args));
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(new("x",42),new[]{Step("toDecimal")},args));
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Compile(new(Guid.NewGuid(),BirthYear()),new Dictionary<Guid,FilterBinding>(),args));
        Assert.Single(args);
    }

    [Fact]
    public void LiteralArgumentsNeverBecomeSqlAndParameterNamesCannotCollide()
    {
        var payload="'; DROP TABLE X;--";
        var args=new List<DapperParam>();
        var expression=ReportExpressionSql.Apply(Birth,new[]{Step("replace",("search","/"),("replacement",payload))},args);
        Assert.DoesNotContain(payload,expression.Sql);
        Assert.Contains("@reportExpr1",expression.Sql);
        Assert.Equal(payload,args[1].Value);
        var next=ReportExpressionSql.Apply(Birth,new[]{Left()},args);
        Assert.Contains("@reportExpr2",next.Sql);
        var collision=new List<DapperParam>{new("REPORTEXPR1",1)};
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(Birth,new[]{Left()},collision));
        Assert.Single(collision);
        var full=Enumerable.Range(0,1800).Select(i=>new DapperParam("p"+i,i)).ToList();
        Assert.Throws<ServiceExeption>(()=>ReportExpressionSql.Apply(Birth,new[]{Left()},full));
        Assert.Equal(1800,full.Count);
    }

    [Fact]
    public void DatePartsRequireRealDateAndReturnInteger()
    {
        foreach(var fn in new[]{"year","month","day"})
        {
            var result=ReportExpressionSql.Apply(new("[p].[ActualDate]",42),new[]{Step(fn)},new());
            Assert.Equal(56,result.SqlType);
            Assert.Equal(fn.ToUpperInvariant()+"([p].[ActualDate])",result.Sql);
        }
    }

    private static DynamicParameters Bind(IEnumerable<DapperParam> args)
    {
        var result=new DynamicParameters();foreach(var a in args)result.Add(a.Name,a.Value);return result;
    }

    [Fact]
    public async Task JalaliTextGroupingAndFilteringMatchHandwrittenSqlServerQuery()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("""
            CREATE TABLE #People(Id int, Birth nvarchar(50) NULL, Deleted bit NOT NULL);
            INSERT #People VALUES(1,N'1373/12/24',0),(2,N'1373/08/15',0),(3,N'1375/02/10',0),
              (4,N'1380/06/21',0),(5,NULL,0),(6,N'bad',0),(7,N'   ',0),
              (8,N'1373/01/01',1),(9,N' 1375/02/12 ',0),(10,N'1372/05/06',0);
            """);
        var args=new List<DapperParam>();
        var year=ReportExpressionSql.Apply(Birth,BirthYear(),args);
        var count=ReportOutputSql.Build("p","Id","Total","Total",56,new("countDistinct",null,null),args);
        var dimensions=new[]{new OutputSqlColumn("Year","Year",year.Sql,false,true,true,true,year.SqlType,true),count};
        var output=ReportOutputSql.Compose(dimensions);
        var actual=(await con.QueryAsync<(int? Year,long Total)>("SELECT "+output.Select+
            " FROM #People p WHERE p.Deleted=0 "+output.GroupBy+" ORDER BY [Year]",Bind(args))).ToList();
        var expected=(await con.QueryAsync<(int? Year,long Total)>("""
            SELECT TRY_CONVERT(int,NULLIF(LEFT(LTRIM(RTRIM(Birth)),4),N'')),COUNT_BIG(DISTINCT Id)
            FROM #People WHERE Deleted=0 GROUP BY TRY_CONVERT(int,NULLIF(LEFT(LTRIM(RTRIM(Birth)),4),N''))
            ORDER BY 1
            """)).ToList();
        Assert.Equal(expected,actual);
        Assert.Equal(new (int?,long)[]{(null,3),(1372,1),(1373,2),(1375,2),(1380,1)},actual.ToArray());

        var condition=ReportFilterSql.Predicate(year,"between",new[]{"1373","1375"},args);
        var filtered=(await con.QueryAsync<(int? Year,long Total)>("SELECT "+output.Select+
            " FROM #People p WHERE p.Deleted=0 AND "+condition+" "+output.GroupBy+" ORDER BY [Year]",Bind(args))).ToArray();
        Assert.Equal(new (int?,long)[]{(1373,2),(1375,2)},filtered);
        var monthArgs=new List<DapperParam>();
        var month=ReportExpressionSql.Apply(Birth,new[]{Step("substring",("start","6"),("length","2"))},monthArgs);
        Assert.Equal("12",await con.QuerySingleAsync<string>("SELECT "+month.Sql+" FROM #People p WHERE Id=1",Bind(monthArgs)));
    }

    [Fact]
    public async Task FunctionsHandleNullUnicodeAndMalformedValuesInSqlServer()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        async Task<T> Evaluate<T>(string source,int type,params FieldTransformation[] steps)
        {
            var args=new List<DapperParam>();
            var result=ReportExpressionSql.Apply(new(source,type),steps,args);
            return await con.QuerySingleAsync<T>("SELECT "+result.Sql,Bind(args));
        }
        Assert.Equal("24",await Evaluate<string>("N'1373/12/24'",231,Step("right",("length","2"))));
        Assert.Equal("آزمون",await Evaluate<string>("N' آزمون '",231,Step("trim")));
        Assert.Equal("ABC",await Evaluate<string>("N'abc'",231,Step("upper")));
        Assert.Equal("abc",await Evaluate<string>("N'ABC'",231,Step("lower")));
        Assert.Equal(10L,await Evaluate<long>("N'1373/12/24  '",231,Step("length")));
        Assert.Equal("1373-12-24",await Evaluate<string>("N'1373/12/24'",231,Step("replace",("search","/"),("replacement","-"))));
        Assert.Equal("نامشخص",await Evaluate<string>("CAST(NULL AS nvarchar(1))",231,Step("coalesce",("value","نامشخص"))));
        Assert.Null(await Evaluate<string?>("N'نامشخص'",231,Step("nullIf",("value","نامشخص"))));
        Assert.Null(await Evaluate<string?>("CAST(NULL AS nvarchar(20))",231,Left()));
        Assert.Null(await Evaluate<int?>("N'not a number'",231,Step("toInteger")));
        Assert.Null(await Evaluate<int?>("N'2147483648'",231,Step("toInteger")));
        Assert.Null(await Evaluate<int?>("N'   '",231,Step("toInteger")));
        Assert.Equal(12.345678m,await Evaluate<decimal>("N'12.345678'",231,Step("toDecimal")));
        Assert.Equal(2026,await Evaluate<int>("CAST('2026-12-04' AS date)",40,Step("year")));
        Assert.Equal(12,await Evaluate<int>("CAST('2026-12-04' AS date)",40,Step("month")));
        Assert.Equal(4,await Evaluate<int>("CAST('2026-12-04' AS date)",40,Step("day")));
    }
}
