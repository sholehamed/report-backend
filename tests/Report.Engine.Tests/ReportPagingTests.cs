using Application.Common.Interfaces;
using Application.Common.Models;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPagingTests
{
    [Theory]
    [InlineData(1, 10, 0)]
    [InlineData(3, 10, 20)]
    [InlineData(2, 25, 25)]
    public void CalculatesOffset(int page, int size, long offset)
        => Assert.Equal(offset, ReportPagingSql.Offset(page, size));

    [Theory]
    [InlineData(0, 10)]
    [InlineData(1, 0)]
    [InlineData(-1, 10)]
    public void RejectsInvalidPaging(int page, int size)
        => Assert.Throws<ArgumentOutOfRangeException>(() => ReportPagingSql.Offset(page, size));

    [Fact]
    public void PageMetadataUsesRequestedPage()
    {
        var result = new PaginatedList<object>(new object[] { 1, 2 }, 12, 2, 10);
        Assert.Equal(2, result.PageNumber);
        Assert.Equal(2, result.TotalPages);
        Assert.True(result.HasPreviousPage);
        Assert.False(result.HasNextPage);
    }

    [Fact]
    public async Task SqlServerReturnsCountAndOnlyRequestedPage()
    {
        var connectionString = Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        // CI explicitly supplies a disposable database; local unit-only runs do not require SQL Server.
        if (string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI") == "true", "REPORT_TEST_SQL is required in CI.");
            return;
        }
        await using var connection = new SqlConnection(connectionString);
        await connection.OpenAsync();
        await connection.ExecuteAsync("CREATE TABLE #employees (Id int NOT NULL, Org int NOT NULL, IsDeleted bit NOT NULL); INSERT INTO #employees VALUES (1,1,0),(2,1,0),(3,1,1),(4,2,0),(5,1,0);");
        var repository = new DapperRepository(connection);
        const string select = "SELECT Id AS Employee_Id FROM #employees WHERE Org = @org AND IsDeleted = 0";
        var batch = ReportPagingSql.BuildBatch(select);
        var (count, rows) = await repository.GetReportPageAsync(batch,
            new() { new("@org", 1), new("reportOffset", 2L), new("reportPageSize", 2) }, default);
        Assert.Equal(3, count);
        Assert.Single(rows);
        var (emptyCount, emptyRows) = await repository.GetReportPageAsync(batch,
            new() { new("org", 99), new("reportOffset", 0L), new("reportPageSize", 2) }, default);
        Assert.Equal(0, emptyCount);
        Assert.Empty(emptyRows);
        var (pastEndCount, pastEndRows) = await repository.GetReportPageAsync(batch,
            new() { new("org", 1), new("reportOffset", 100L), new("reportPageSize", 2) }, default);
        Assert.Equal(3, pastEndCount);
        Assert.Empty(pastEndRows);
    }
}
