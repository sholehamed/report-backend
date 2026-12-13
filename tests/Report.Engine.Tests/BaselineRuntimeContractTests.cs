using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class BaselineRuntimeContractTests
{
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
