using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class ExistingMetadataUpgradeTests
{
    [Fact]
    public async Task ScriptInventoriesThenRollsBackOnMismatchAndIsRerunnableWithoutChangingOldRows()
    {
        var connectionString=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(connectionString))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        // Never run this upgrade on the supplied catalog. Only a fresh,
        // randomly named disposable database on the test SQL Server is used.
        var database="Rpt45Upgrade_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(connectionString){InitialCatalog="master",Pooling=false};
        await using var master=new SqlConnection(builder.ConnectionString);
        await master.OpenAsync();
        await Execute(master,$"CREATE DATABASE [{database}];");
        try
        {
            builder.InitialCatalog=database;
            await using var db=new SqlConnection(builder.ConnectionString);
            await db.OpenAsync();
            foreach(var table in new[]{"ConditionGroup","Field","Operator","ReportCategory","ReportField","ReportTable","SqlDatabase","Table","TableRelation"})
                await Execute(db,$"CREATE TABLE dbo.[{table}](GUID uniqueidentifier NOT NULL PRIMARY KEY);");
            await Execute(db,"CREATE TABLE dbo.Report(GUID uniqueidentifier NOT NULL PRIMARY KEY, OldTitle nvarchar(64) NOT NULL); INSERT dbo.Report VALUES(NEWID(),N'Existing report');");

            var inventory=(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-45-upgrade-existing-report.sql")))
                .Replace("DECLARE @ExpectedDatabase sysname = N'ASD_Report';",$"DECLARE @ExpectedDatabase sysname = N'{database}';");
            var apply=inventory.Replace("DECLARE @Apply bit = 0;","DECLARE @Apply bit = 1;");
            Assert.NotEqual(inventory,apply);
            await Execute(db,inventory);
            Assert.Equal(0,await Scalar(db,"SELECT CASE WHEN OBJECT_ID(N'dbo.CustomQuerySource',N'U') IS NULL THEN 0 ELSE 1 END;"));

            // A schema conflict must not leave the preceding upgrades applied.
            await Execute(db,"CREATE TABLE dbo.CustomQuerySource(GUID uniqueidentifier NOT NULL PRIMARY KEY);");
            await Assert.ThrowsAsync<SqlException>(()=>Execute(db,apply));
            Assert.Equal(0,await Scalar(db,"SELECT @@TRANCOUNT;"));
            Assert.Equal(0,await Scalar(db,"SELECT CASE WHEN OBJECT_ID(N'dbo.Permission',N'U') IS NULL AND COL_LENGTH(N'dbo.Report',N'OutputColumnsJson') IS NULL THEN 0 ELSE 1 END;"));
            await Execute(db,"DROP TABLE dbo.CustomQuerySource;"); // deliberately malformed test object
            await Execute(db,apply);
            await Execute(db,apply);
            Assert.Equal(9,await Scalar(db,"SELECT COUNT(*) FROM sys.tables WHERE name IN (N'CustomQuerySource',N'CustomQueryRevision',N'QueryReportDesign',N'ComposedReportDesign',N'ReportParameterProfile',N'IndependentReportDesign',N'IndependentReportDataset',N'IndependentReportLayout',N'IndependentExportJob');"));
            Assert.Equal(1,await Scalar(db,"SELECT COUNT(*) FROM dbo.Report WHERE OldTitle=N'Existing report';"));
            Assert.Equal(1,await Scalar(db,"SELECT CASE WHEN COL_LENGTH(N'dbo.[Table]',N'OrgLocationColumn') IS NOT NULL AND COL_LENGTH(N'dbo.Report',N'OutputColumnsJson') IS NOT NULL THEN 1 ELSE 0 END;"));
            Assert.Equal(0,await Scalar(db,"SELECT CASE WHEN OBJECT_ID(N'dbo.__EFMigrationsHistory',N'U') IS NULL THEN 0 ELSE 1 END;"));
        }
        finally
        {
            await Execute(master,$"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}];");
        }
    }

    private static async Task Execute(SqlConnection db,string sql)
    {
        await using var command=new SqlCommand(sql,db){CommandTimeout=120};
        await command.ExecuteNonQueryAsync();
    }
    private static async Task<int> Scalar(SqlConnection db,string sql)
    {
        await using var command=new SqlCommand(sql,db);
        return Convert.ToInt32(await command.ExecuteScalarAsync());
    }
}
