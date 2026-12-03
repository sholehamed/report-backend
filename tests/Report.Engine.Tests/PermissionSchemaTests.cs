using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class PermissionSchemaTests
{
    [Fact]
    public async Task CreatesPermissionSchemaAndRejectsDuplicateActiveGrant()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        // Run in an isolated new database, not in the configured report database.
        var dbName="RptPermission_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{dbName}]");
        try
        {
            builder.InitialCatalog=dbName;
            await using var con=new SqlConnection(builder.ConnectionString);
            await con.OpenAsync();
            await con.ExecuteAsync("CREATE TABLE dbo.Field(GUID uniqueidentifier NOT NULL PRIMARY KEY)");
            var script=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-04-permission.sql"));
            await con.ExecuteAsync(script);
            await con.ExecuteAsync(script);
            var f=Guid.NewGuid();var role=Guid.NewGuid();var empty=Guid.Empty;
            await con.ExecuteAsync("INSERT INTO dbo.Field VALUES (@f)",new{f});
            const string grant="INSERT INTO dbo.Permission (GUID,FieldGUID,RoleGUID,OrglocationGUID,Created,CreatedBy,CreatedByIP,LastModified,LastModifiedBy,LastModifiedByIP,IsDelete) VALUES (NEWID(),@f,@role,@empty,GETDATE(),@empty,'',GETDATE(),@empty,'',0)";
            await con.ExecuteAsync(grant,new{f,role,empty});
            await Assert.ThrowsAsync<SqlException>(async()=>{await con.ExecuteAsync(grant,new{f,role,empty});});
            await con.ExecuteAsync("UPDATE dbo.Permission SET IsDelete=1");
            await con.ExecuteAsync(grant,new{f,role,empty});
            Assert.Equal(1,await con.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM dbo.Permission WHERE IsDelete=0"));
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{dbName}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{dbName}]");
        }
    }
}
