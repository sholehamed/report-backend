using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;
public class SourcePolicyTests
{
    [Fact]
    public void UserConditionsDoNotBecomeSql()
    {
        var parameters = new List<DapperParam>();
        var value = "'x' OR 1=1 --";
        Assert.Equal("[e].[Name] = @reportCondition0",ReportConditionSql.Build("[e].[Name]",1,value,parameters));
        Assert.Equal(value,parameters.Single().Value);
        Assert.Equal("[e].[Name] LIKE @reportCondition1",ReportConditionSql.Build("[e].[Name]",9,"abc",parameters));
        Assert.Equal("%abc%",parameters.Last().Value);
    }
    [Fact]
    public void RejectsWrongOrganizationType()
    {
        var source = new SqlSourceInfo("Table","dbo","Employees",new[]{new SourceColumn{ColumnName="OrgLocationGUID",SystemTypeId=56}});
        Assert.Throws<ServiceExeption>(()=>SqlSourceMetadata.Predicates(source,"e"));
    }
    [Fact]
    public async Task ReadsPhysicalTablesAndViewsAndFiltersResults()
    {
        var cs = Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if (string.IsNullOrWhiteSpace(cs)) { Assert.False(Environment.GetEnvironmentVariable("CI")=="true"); return; }
        await using var connection = new SqlConnection(cs);
        await connection.OpenAsync();
        var suffix = Guid.NewGuid().ToString("N");
        var table = "Rpt_"+suffix;
        var view = "RptView_"+suffix;
        var orgA=Guid.NewGuid(); var orgB=Guid.NewGuid();
        try
        {
            await connection.ExecuteAsync($"CREATE TABLE dbo.[{table}] (Id int PRIMARY KEY, OrgLocationGUID uniqueidentifier, IsDeleted bit); INSERT INTO dbo.[{table}] VALUES (1,@a,0),(2,@a,1),(3,@b,0);",new{a=orgA,b=orgB});
            await connection.ExecuteAsync($"CREATE VIEW dbo.[{view}] AS SELECT Id,OrgLocationGUID,IsDeleted FROM dbo.[{table}]");
            var t = new SourceReference(connection.Database,"dbo",table);
            var v = new SourceReference(connection.Database,"dbo",view);
            var reader = new SqlSourceMetadata(new DapperRepository(connection));
            var sources = await reader.ReadAsync(new[]{t,v},default);
            Assert.Equal("Table",sources[t].ObjectType);
            Assert.Equal("View",sources[v].ObjectType);
            Assert.True(sources[t].Columns.Single(c=>c.ColumnName=="Id").IsPrimaryKey);
            foreach(var key in new[]{t,v})
            {
                var predicates = SqlSourceMetadata.Predicates(sources[key],"e");
                var ids = (await connection.QueryAsync<int>($"SELECT Id FROM dbo.[{key.Name}] e WHERE "+string.Join(" AND ",predicates),new{CurrentOrgLocationGUID=orgA})).ToList();
                Assert.Equal(new[]{1},ids);
            }
        }
        finally
        {
            await connection.ExecuteAsync($"DROP VIEW IF EXISTS dbo.[{view}]; DROP TABLE IF EXISTS dbo.[{table}];");
        }
    }
}
