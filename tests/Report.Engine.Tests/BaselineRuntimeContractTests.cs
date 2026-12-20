using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class BaselineRuntimeContractTests
{
    [Fact]
    public async Task OrdinaryPivotStreams45000AuthorizedRowsWithBooleanAxesAndExactTotals()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        var org=Guid.NewGuid();var other=Guid.NewGuid();
        await con.ExecuteAsync("CREATE TABLE #LargePivot(Major int, Gender bit, Amount int, OrgLocationGUID uniqueidentifier, IsDeleted bit);");
        // Deterministic 45,000 matching rows, plus two rows that must remain outside the report.
        await con.ExecuteAsync("""
            WITH D(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) v(n)),
            N(n) AS (SELECT a.n+10*b.n+100*c.n+1000*d.n+10000*e.n FROM D a CROSS JOIN D b CROSS JOIN D c CROSS JOIN D d CROSS JOIN D e)
            INSERT #LargePivot SELECT n%3,CONVERT(bit,n%2),2,@org,0 FROM N WHERE n<45000;
            INSERT #LargePivot VALUES (4,1,999,@other,0),(4,1,999,@org,1);
            """,new{org,other});
        var major=Guid.NewGuid();var gender=Guid.NewGuid();var amount=Guid.NewGuid();var id=Guid.NewGuid();
        var compiled=new ReportGetQueryDTO{Query="SELECT Major,Gender,Amount FROM #LargePivot WHERE OrgLocationGUID=@org AND IsDeleted=0"};
        compiled.Columns.AddRange(new[]{
            new TableConfig{Name="Major",PersianName="رشته",OutputGuid=major,IsNumeric=true},
            new TableConfig{Name="Gender",PersianName="جنسیت",OutputGuid=gender},
            new TableConfig{Name="Amount",PersianName="مقدار",OutputGuid=amount,IsNumeric=true}});
        var request=new LegacyPivotRequest(new[]{major},new[]{gender},new[]{
            new LegacyPivotMeasure(Guid.NewGuid(),"تعداد","countRows"),
            new LegacyPivotMeasure(Guid.NewGuid(),"مجموع","sum",amount),
            new LegacyPivotMeasure(Guid.NewGuid(),"میانگین","avg",amount)});
        var result=await LegacyReportPivot.Read(id,compiled,request,new[]{new DapperParam("org",org)},con,default);
        Assert.Equal(45_000,result.SourceRows);
        Assert.Equal(new[]{"45000","90000","2"},result.GrandTotals);
        Assert.Equal(3,result.Rows.Count);Assert.Equal(2,result.Columns.Count);
        Assert.Equal(new[]{"false"},result.Columns[0]);Assert.Equal(new[]{"true"},result.Columns[1]);
        Assert.All(result.Rows,r=>Assert.Equal(new[]{"15000","30000","2"},r.Totals));
        Assert.All(result.Rows,r=>Assert.All(r.Cells,c=>Assert.Equal(new[]{"7500","15000","2"},c)));
    }

    [Fact]
    public async Task LegacyManualZeroAndDateRangeKeepExactScopedResults()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        await using var con=new SqlConnection(cs);
        await con.OpenAsync();
        var org=Guid.NewGuid();
        var other=Guid.NewGuid();
        await con.ExecuteAsync("""
            CREATE TABLE #BaselineReport(Id int, Status int, CreatedAt datetime2,
                OrgLocationGUID uniqueidentifier, IsDeleted bit);
            """);
        // Create the local temp table in the connection scope, not the parameterized batch scope.
        await con.ExecuteAsync("""
            INSERT #BaselineReport VALUES
                (1,0,'2026-12-01T00:00:00',@org,0),
                (2,0,'2026-12-02T23:59:59.9999999',@org,0),
                (3,0,'2026-12-03T00:00:00',@org,0),
                (4,1,'2026-12-02T12:00:00',@org,0),
                (5,0,'2026-12-02T12:00:00',@other,0),
                (6,0,'2026-12-02T12:00:00',@org,1),
                (7,0,'2026-11-30T23:59:59',@org,0);
            """,new{org,other});

        var status=Guid.NewGuid();var date=Guid.NewGuid();
        var statusFilter=Guid.NewGuid();var dateFilter=Guid.NewGuid();
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),
            new(){new(statusFilter,status,"وضعیت","select","eq",new(){new("0","فعال"),new("1","غیرفعال")}),
                  new(dateFilter,date,"بازه","range","between",new())});
        var roundTrip=ReportFilterSql.Read(ReportFilterSql.Write(doc));
        var bindings=new Dictionary<Guid,FilterBinding>{{status,new("[p].[Status]",56)},{date,new("[p].[CreatedAt]",42)}};
        var args=new List<DapperParam>();
        var predicate=ReportFilterSql.Compile(roundTrip,bindings,
            new[]{new RuntimeValue(statusFilter,new(){"0"}),new RuntimeValue(dateFilter,new(){"2026-12-01","2026-12-02"})},args);
        Assert.Equal(3,args.Count);
        Assert.DoesNotContain("2026-12",predicate);
        Assert.Contains("[p].[CreatedAt] <",predicate);

        var source=new SqlSourceInfo("Table","dbo","BaselineReport",new List<SourceColumn>{
            new(){ColumnName="OrgLocationGUID",SystemTypeId=36},
            new(){ColumnName="IsDeleted",SystemTypeId=104}});
        var mandatory=string.Join(" AND ",SqlSourceMetadata.Predicates(source,"p"));
        var parameters=new DynamicParameters();
        foreach(var arg in args)parameters.Add(arg.Name,arg.Value);
        parameters.Add("CurrentOrgLocationGUID",org);
        var ids=await con.QueryAsync<int>("SELECT p.Id FROM #BaselineReport p WHERE "+mandatory+" AND "+predicate+" ORDER BY p.Id",parameters);
        Assert.Equal(new[]{1,2},ids.ToArray());
    }
}
