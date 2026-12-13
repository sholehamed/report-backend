using System.Net;
using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Dapper;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Report.Engine.Tests;

public class CustomQueryMetadataTests
{
    [Fact]
    public async Task VerifiesSavedRevisionWithRestrictedLoginAndLiveMetadata()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }

        // All database objects and credentials below are disposable test fixtures.
        var suffix=Guid.NewGuid().ToString("N");
        var database="Rpt31Meta_"+suffix;
        var login="rpt31_reader_"+suffix;
        var password="Rpt31!aA9_"+Guid.NewGuid().ToString("N");
        var principal=SqlSourceMetadata.Quote(login);
        var admin=new SqlConnectionStringBuilder(cs){InitialCatalog=database,Pooling=false};
        var master=new SqlConnectionStringBuilder(cs){InitialCatalog="master",Pooling=false};
        var reader=new SqlConnectionStringBuilder(admin.ConnectionString){IntegratedSecurity=false,UserID=login,Password=password};
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(admin.ConnectionString).Options;

        var accessor=new HttpContextAccessor{HttpContext=new DefaultHttpContext()};
        accessor.HttpContext.Connection.RemoteIpAddress=IPAddress.Loopback;
        accessor.HttpContext.Request.Headers.Authorization="Bearer report-local-demo:demo-admin";
        accessor.HttpContext.Request.Headers["UserRole"]="101";
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
        var config=builder.Configuration;
        var role=DemoIdentityRoles.Roles.Single(r=>r.Code==101).Guid;
        var org=Guid.NewGuid();
        config["Report:EnableDemoRole"]="true";config["Report:EnableDemoOrganization"]="true";
        config["Report:DemoOrganizationGuid"]=org.ToString();
        config["Report:EnableCustomQueryDrafts"]="true";
        config["Report:CustomQueryAuthorRoles:0"]=role.ToString();
        var external=new ExternalService(accessor,builder.Environment,config);

        var catalog=new SqlDatabase{FaName="آزمایشی",EnName=database,CreatedByIP="",LastModifiedByIP=""};
        var category=new ReportCategory{Title="آزمایشی",CreatedByIP="",LastModifiedByIP=""};
        var table=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="آزمایش",EnName="LabRows",Schema="dbo",KeyName="Id",CreatedByIP="",LastModifiedByIP=""};
        var fields=new[]{("Id","int"),("Score","decimal"),("ComputedScore","decimal")}.Select(f=>new Field{
            TableGUID=table.GUID,Name=f.Item1,EnName=f.Item1,FieldType=f.Item2,CreatedByIP="",LastModifiedByIP=""}).ToArray();
        var grants=fields.Select(f=>new Permission{FieldGuid=f.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
        var key=$"Report:CustomQueryConnections:{catalog.GUID:D}:ConnectionString";

        await using var masterConnection=new SqlConnection(master.ConnectionString);
        await masterConnection.OpenAsync();
        await using var db=new ApplicationDbContext(options,new AuthService(accessor));
        var loginCreated=false;
        try
        {
            await db.Database.EnsureCreatedAsync();
            db.AddRange(catalog,category,table);db.AddRange(fields);db.AddRange(grants);
            await db.SaveChangesAsync();
            await masterConnection.ExecuteAsync("CREATE LOGIN "+principal+" WITH PASSWORD = '"+password+"', CHECK_POLICY=OFF, CHECK_EXPIRATION=OFF");
            loginCreated=true;
            await using var source=new SqlConnection(admin.ConnectionString);
            await source.OpenAsync();
            await source.ExecuteAsync("""
                CREATE TABLE dbo.LabRows(Id int NOT NULL, Score decimal(12,2) NULL,
                  ComputedScore AS (Score+1), Secret int NULL, OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL);
                """);
            await source.ExecuteAsync("CREATE USER "+principal+" FOR LOGIN "+principal+"; GRANT SELECT ON OBJECT::dbo.LabRows TO "+principal+";");
            await source.ExecuteAsync("INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted) VALUES(1,12.34,99,@org,0)",new{org});

            var policy=new ReportFieldPolicy(db,external);
            var store=new CustomQueryDraftStore(db,policy,external,config);
            var service=new CustomQueryMetadataService(db,store,policy,external,config,new CustomQueryMetadataVerifier(config));
            var draft=new CustomQueryDraft(1,catalog.GUID,"گزارش",
                "SELECT Id, Score, COUNT(Score) AS Total FROM dbo.LabRows WHERE Score >= @min GROUP BY Id, Score",
                new[]{new CustomQueryParameter("@min","حداقل","decimal",true,"user")},
                new[]{new CustomQueryOutputLabel(2,"Score","امتیاز"),new CustomQueryOutputLabel(3,"Total","تعداد")});
            var first=await store.Create(draft);
            var second=await store.Save(first.QueryGuid,first.RevisionGuid,draft with{
                OutputLabels=new[]{new CustomQueryOutputLabel(2,"Score","امتیاز جدید")}});
            var values=new Dictionary<string,string?>{{"@min","0.1"}};

            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            config["Report:EnableCustomQueryMetadata"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            config[key]=new SqlConnectionStringBuilder(reader.ConnectionString){InitialCatalog="master"}.ConnectionString;
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            config[key]=admin.ConnectionString;
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            config[key]=reader.ConnectionString;

            var old=await service.Verify(first.QueryGuid,first.RevisionGuid,values);
            Assert.True(old.MetadataVerified);Assert.False(old.ExecutionAllowed);
            Assert.Equal(first.RevisionGuid,old.RevisionGuid);
            Assert.Equal(3,old.Columns.Count);
            Assert.Equal(56,old.Columns[0].SqlType);Assert.False(old.Columns[0].Nullable);
            Assert.Equal("امتیاز",old.Columns[1].Label);Assert.True(old.Columns[1].Nullable);
            Assert.Equal("decimal(12,2)",old.Columns[1].SqlTypeName);
            Assert.Equal((byte)12,old.Columns[1].Precision);Assert.Equal((byte)2,old.Columns[1].Scale);
            Assert.Equal("تعداد",old.Columns[2].Label);Assert.Equal(56,old.Columns[2].SqlType);
            Assert.Equal("امتیاز جدید",(await service.Verify(second.QueryGuid,second.RevisionGuid,values)).Columns[1].Label);
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,Guid.Empty,values));

            foreach(var sql in new[]{"SELECT ComputedScore FROM dbo.LabRows","SELECT Secret FROM dbo.LabRows"})
            {
                var forbidden=await store.Create(new(1,catalog.GUID,"پیش‌نویس",sql,Array.Empty<CustomQueryParameter>()));
                await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(forbidden.QueryGuid,forbidden.RevisionGuid,new Dictionary<string,string?>()));
            }
            // Validate actual SQL permissions independently of ApplicationIntent.
            await using(var readOnly=new SqlConnection(reader.ConnectionString))
            {
                await readOnly.OpenAsync();
                Assert.Equal(1,await readOnly.QuerySingleAsync<int>("SELECT COUNT(*) FROM dbo.LabRows"));
                await Assert.ThrowsAsync<SqlException>(()=>readOnly.ExecuteAsync("UPDATE dbo.LabRows SET Score=0"));
            }
            await source.ExecuteAsync("GRANT UPDATE ON OBJECT::dbo.LabRows TO "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            await source.ExecuteAsync("REVOKE UPDATE ON OBJECT::dbo.LabRows FROM "+principal);
            await source.ExecuteAsync("GRANT UPDATE ON OBJECT::dbo.LabRows (Score) TO "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            await source.ExecuteAsync("REVOKE UPDATE ON OBJECT::dbo.LabRows (Score) FROM "+principal);
            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabRows FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabRows TO "+principal);
            // Revoking an application grant must also invalidate the metadata path.
            grants[1].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            Assert.Equal(12.34m,await source.QuerySingleAsync<decimal>("SELECT Score FROM dbo.LabRows"));
        }
        finally
        {
            try{await db.Database.EnsureDeletedAsync();}
            finally{if(loginCreated)await masterConnection.ExecuteAsync("DROP LOGIN "+principal);}
        }
    }
}
