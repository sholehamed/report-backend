using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class OutputTransformationTests
{
    private static readonly Guid Field=Guid.NewGuid();
    private static FieldTransformation Left()=>new("left",new(){{"length","4"}});
    private static FieldTransformation Number()=>new("toInteger",new());
    private static OutputColumnDefinition Definition(string mode,params FieldTransformation[] steps)
        =>new(Guid.NewGuid(),Field,mode,"سال",null,Transformations:steps.Length==0?null:steps.ToList());
    private static OutputSqlColumn Build(OutputColumnDefinition d,List<DapperParam> args)
        =>ReportOutputSql.BuildDefinition(d,"p","Birth",OutputColumnDocument.Alias(d.Guid),"Birth",231,
            _=>new("[p].[Birth]",231),args);

    [Fact]
    public void LegacyJsonAndOutputRemainUnchangedWithoutTransformations()
    {
        var old=Definition("raw");
        var json=OutputColumnDocument.Write(new[]{old});
        Assert.DoesNotContain("transformations",json);
        Assert.Null(OutputColumnDocument.Read(json)![0].Transformations);
        var args=new List<DapperParam>();
        var legacy=ReportOutputSql.Build("p","Birth",OutputColumnDocument.Alias(old.Guid),"Birth",231,new("raw","سال",null),args);
        Assert.Equal(legacy,Build(old,args));
        Assert.Equal(legacy,Build(old with{Transformations=new()},args));
        Assert.Empty(args);
        var transformed=Definition("group",Left(),Number());
        var restored=OutputColumnDocument.Read(OutputColumnDocument.Write(new[]{old,transformed}))!;
        Assert.Equal(transformed.Guid,restored[1].Guid);
        Assert.Equal(Field,restored[1].ReportFieldGuid);
        Assert.Equal("4",restored[1].Transformations![0].Arguments["length"]);
        Assert.Equal("toInteger",restored[1].Transformations![1].Function);
        Assert.Single(ReportOutputVisibility.Select(restored,new[]{Field}).Where(x=>x.Transformations?.Count>0));
        Assert.Empty(ReportOutputVisibility.Select(restored,Array.Empty<Guid>()));
    }

    [Fact]
    public void TypeAndCompatibilityAreValidatedForSaveAndExecution()
    {
        var group=Definition("group",Left(),Number());
        var args=new List<DapperParam>();
        var result=Build(group,args);
        Assert.True(result.IsNumeric);
        Assert.True(result.GroupRequested);
        Assert.Equal(56,result.ResultType);
        Assert.Single(args);
        var sql=ReportOutputSql.Compose(new[]{result});
        Assert.Contains(result.Expression,sql.Select);
        Assert.Equal("GROUP BY "+result.Expression,sql.GroupBy);
        Assert.False(Build(Definition("group",Left()),new()).IsNumeric);
        Assert.Throws<ServiceExeption>(()=>Build(Definition("sum",Left()),new()));
        Assert.True(Build(Definition("sum",Left(),Number()),new()).IsNumeric);
        foreach(var mode in new[]{"formula","countRows"})
            Assert.Throws<ServiceExeption>(()=>Build(Definition(mode,Left()),new()));
        var conditional=group with{CaseDefinition=new(new[]{new CaseBranch("eq","1","A")},"B")};
        OutputColumnDocument.Validate(new[]{conditional});
        var caseOutput=Build(conditional,new());
        Assert.Contains("CASE WHEN TRY_CONVERT(int",caseOutput.Expression);
        Assert.False(caseOutput.IsNumeric);
        Assert.Equal(231,caseOutput.ResultType);
        Assert.Throws<ServiceExeption>(()=>Build(Definition("group",new FieldTransformation("unknown",new())),new()));
    }

    [Fact]
    public async Task TransformedOutputGroupingSortingAndPagingUseRealSqlServer()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #Birth(Id int, Birth nvarchar(32)); INSERT #Birth VALUES(1,N'1373/12/24'),(2,N'1373/01/02'),(3,N'1375/02/03'),(4,N'bad'),(5,NULL);");
        var year=Definition("group",Left(),Number()) with{SortDirection="desc",SortPriority=1};
        var count=new OutputColumnDefinition(Guid.NewGuid(),Guid.NewGuid(),"countDistinct","تعداد",null);
        var args=new List<DapperParam>();
        var cols=new[]{Build(year,args),ReportOutputSql.BuildDefinition(count,"p","Id",OutputColumnDocument.Alias(count.Guid),"Id",56,_=>new("[p].[Id]",56),args)};
        var composed=ReportOutputSql.Compose(cols);
        var rules=ReportResultRules.Compile(new[]{year,count},cols,args);
        Assert.Single(rules.Sort);
        var parameters=new DynamicParameters();foreach(var a in args)parameters.Add(a.Name,a.Value);
        var actual=(await con.QueryAsync<(int? Year,long Total)>("SELECT "+composed.Select+" FROM #Birth p "+composed.GroupBy+ReportResultRules.OrderClause(rules.Sort),parameters)).ToArray();
        Assert.Equal(new (int?,long)[]{(1375,1),(1373,2),(null,2)},actual);
        var pageArgs=args.ToList();pageArgs.Add(new("reportOffset",0));pageArgs.Add(new("reportPageSize",2));
        var (total,page)=await new DapperRepository(con).GetReportPageAsync(ReportPagingSql.BuildBatch("SELECT "+composed.Select+" FROM #Birth p "+composed.GroupBy),pageArgs,default);
        Assert.Equal(3,total);Assert.Equal(2,page.Count());
        var text=Definition("group",Left());
        var textArgs=new List<DapperParam>();
        var textCols=new[]{Build(text,textArgs),cols[1]};
        var textSql=ReportOutputSql.Compose(textCols);
        var dp=new DynamicParameters();foreach(var a in textArgs)dp.Add(a.Name,a.Value);
        var groups=(await con.QueryAsync<(string? Year,long Total)>("SELECT "+textSql.Select+" FROM #Birth p "+textSql.GroupBy,dp)).ToArray();
        Assert.Contains(("1373",2L),groups);
        Assert.Contains(("bad",1L),groups);
    }
}
