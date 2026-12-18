using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using Microsoft.Extensions.Configuration;
using web.Infrastructure;
using Xunit;

namespace Report.Engine.Tests;
public class DesignTimeContextTests
{
    private static IConfiguration Config(string? provider,string? connection)=>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["DbType"]=provider,["ConnectionStrings:ReportSqlServer"]=connection
        }).Build();

    [Fact]
    public void DesignTimeContextUsesSqlServerModelAndExistingMigrationHistoryWithoutIdentityOrWebHost()
    {
        using var context=ApplicationDbContextDesignTimeFactory.CreateForConfiguration(
            Config("2","Server=design-fixture;Database=metadata;Integrated Security=true;"));
        Assert.Equal("Microsoft.EntityFrameworkCore.SqlServer",context.Database.ProviderName);
        var connection=new SqlConnectionStringBuilder(context.Database.GetDbConnection().ConnectionString);
        Assert.Equal("metadata",connection.InitialCatalog);
        Assert.NotNull(context.Model.FindEntityType(typeof(Domain.Entities.CustomQuerySource)));
        Assert.NotNull(context.Model.FindEntityType(typeof(Domain.Entities.IndependentReportLayout)));
        Assert.NotNull(context.GetService<IMigrationsAssembly>().ModelSnapshot);
        Assert.Contains("20250617141615_aaa",context.GetService<IMigrationsAssembly>().Migrations.Keys);
        Assert.Equal(System.Data.ConnectionState.Closed,context.Database.GetDbConnection().State);
    }

    [Fact]
    public void NoDefaultConnectionAndNoCrossProviderSnapshot()
    {
        foreach(var provider in new string?[]{null,"1","3"})
            Assert.Contains("DbType=2",Assert.Throws<InvalidOperationException>(()=>
                ApplicationDbContextDesignTimeFactory.CreateForConfiguration(Config(provider,"Server=unused;Database=metadata;"))).Message);
        Assert.Contains("ConnectionStrings:ReportSqlServer",Assert.Throws<InvalidOperationException>(()=>
            ApplicationDbContextDesignTimeFactory.CreateForConfiguration(Config("2",null))).Message);
    }
}
