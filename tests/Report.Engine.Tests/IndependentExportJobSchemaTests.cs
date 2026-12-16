using Dapper;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentExportJobSchemaTests
{
    [Fact]
    public async Task RerunnableUpgradeEnforcesScopedIdempotencyStateAndOptimisticConcurrency()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        var database="RptExportJob_"+Guid.NewGuid().ToString("N");
        var builder=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(builder.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        try
        {
            builder.InitialCatalog=database;
            await using var con=new SqlConnection(builder.ConnectionString);
            await con.OpenAsync();
            await con.ExecuteAsync("CREATE TABLE dbo.IndependentReportDesign(GUID uniqueidentifier NOT NULL PRIMARY KEY); CREATE TABLE dbo.IndependentReportLayout(GUID uniqueidentifier NOT NULL PRIMARY KEY);");
            var script=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36E6b-export-job.sql"));
            await con.ExecuteAsync(script);
            await con.ExecuteAsync(script);
            Assert.Equal(1,await con.ExecuteScalarAsync<int>("SELECT COUNT(*) FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.IndependentExportJob') AND name=N'IX_IndependentExportJob_OwnerReportHistory'"));
            var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(builder.ConnectionString).Options;
            var user=Guid.NewGuid();var role=Guid.NewGuid();var org=Guid.NewGuid();var key=Guid.NewGuid();
            var ticks=DateTimeOffset.UtcNow.UtcTicks;
            IndependentExportJobRow Row(Guid organization)=>new(){
                GUID=Guid.NewGuid(),UserGuid=user,RoleGuid=role,OrganizationGuid=organization,
                ReportGuid=Guid.NewGuid(),DefinitionStamp=new string('a',64),Format="pdf",
                IdempotencyKey=key,InputsJson="[]",Fingerprint=new string('b',64),Status="Queued",
                Revision=1,CreatedUtcTicks=ticks,UpdatedUtcTicks=ticks
            };
            var job=Row(org);
            await using(var first=new ApplicationDbContext(options,null!))
            {
                first.IndependentExportJob.Add(job);
                first.IndependentExportJob.Add(Row(Guid.NewGuid()));
                await first.SaveChangesAsync();
            }
            await using(var duplicate=new ApplicationDbContext(options,null!))
            {
                duplicate.IndependentExportJob.Add(Row(org));
                await Assert.ThrowsAsync<DbUpdateException>(()=>duplicate.SaveChangesAsync());
            }
            await using(var invalid=new ApplicationDbContext(options,null!))
            {
                var broken=Row(Guid.NewGuid());broken.Status="Succeeded";
                invalid.IndependentExportJob.Add(broken);
                await Assert.ThrowsAsync<DbUpdateException>(()=>invalid.SaveChangesAsync());
            }
            await using(var writer=new ApplicationDbContext(options,null!))
            await using(var stale=new ApplicationDbContext(options,null!))
            {
                var current=await writer.IndependentExportJob.SingleAsync(x=>x.GUID==job.GUID);
                var old=await stale.IndependentExportJob.SingleAsync(x=>x.GUID==job.GUID);
                current.Status="Running";current.Attempts=1;current.Lease=Guid.NewGuid();
                current.LeaseUntilUtcTicks=ticks+TimeSpan.FromSeconds(30).Ticks;
                current.Revision=2;await writer.SaveChangesAsync();
                old.Status="Cancelled";old.Revision=2;
                await Assert.ThrowsAsync<DbUpdateConcurrencyException>(()=>stale.SaveChangesAsync());
            }
            await using(var reopened=new ApplicationDbContext(options,null!))
            {
                var actual=await reopened.IndependentExportJob.AsNoTracking().SingleAsync(x=>x.GUID==job.GUID);
                Assert.Equal("Running",actual.Status);Assert.Equal(2L,actual.Revision);Assert.NotNull(actual.Lease);
                Assert.Equal(2,await reopened.IndependentExportJob.CountAsync());
            }
        }
        finally
        {
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
