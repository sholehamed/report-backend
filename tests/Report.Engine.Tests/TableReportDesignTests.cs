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

public class TableReportDesignTests
{
    [Fact]
    public async Task CreatesPinnedDesignFromAuthorizedTableFieldsAndKeepsRowScope()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        var suffix=Guid.NewGuid().ToString("N");
        var database="Rpt51B_"+suffix;
        var login="rpt51b_"+suffix;
        var password="Rpt51!aA9_"+suffix;
        var principal=SqlSourceMetadata.Quote(login);
        var admin=new SqlConnectionStringBuilder(cs){InitialCatalog=database,Pooling=false};
        var reader=new SqlConnectionStringBuilder(admin.ConnectionString){IntegratedSecurity=false,UserID=login,Password=password};
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(admin.ConnectionString).Options;
        var accessor=new HttpContextAccessor{HttpContext=new DefaultHttpContext()};
        accessor.HttpContext.Connection.RemoteIpAddress=IPAddress.Loopback;
        accessor.HttpContext.Request.Headers.Authorization="Bearer report-local-demo:demo-admin";
        accessor.HttpContext.Request.Headers["UserRole"]="101";
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
        var config=builder.Configuration;
        var org=Guid.NewGuid();
        var role=DemoIdentityRoles.Roles.Single(r=>r.Code==101).Guid;
        foreach(var flag in new[]{"EnableDemoRole","EnableDemoOrganization","EnableCustomQueryDrafts",
            "EnableCustomQueryMetadata","EnableCustomQueryPreview","EnableQueryReportDesigns","EnableIndependentDatasetDesigns"})
            config["Report:"+flag]="true";
        config["Report:DemoOrganizationGuid"]=org.ToString();
        config["Report:CustomQueryAuthorRoles:0"]=role.ToString();
        var external=new ExternalService(accessor,builder.Environment,config);
        var catalog=new SqlDatabase{FaName="آزمایشی",EnName=database,CreatedByIP="",LastModifiedByIP=""};
        var category=new ReportCategory{Title="آزمایشی",CreatedByIP="",LastModifiedByIP=""};
        var table=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="پرسنل",EnName="LabPeople",
            KeyName="Id",Schema="dbo",EnableSoftDeleteFilter=true,SoftDeleteColumn="IsDeleted",EnableOrgLocationFilter=true,
            OrgLocationColumn="OrgLocationGUID",CreatedByIP="",LastModifiedByIP=""};
        Field Field(string name,string label,string type)=>new(){TableGUID=table.GUID,EnName=name,Name=label,FieldType=type,CreatedByIP="",LastModifiedByIP=""};
        var first=Field("Given Name","نام","nvarchar");var last=Field("Surname","نام خانوادگی","nvarchar");
        var secret=Field("Secret","محرمانه","int");
        config[$"Report:CustomQueryConnections:{catalog.GUID:D}:ConnectionString"]=reader.ConnectionString;
        await using var master=new SqlConnection(new SqlConnectionStringBuilder(cs){InitialCatalog="master",Pooling=false}.ConnectionString);
        await master.OpenAsync();
        await using var db=new ApplicationDbContext(options,new AuthService(accessor));
        var loginCreated=false;
        try
        {
            await db.Database.EnsureCreatedAsync();
            db.AddRange(catalog,category,table,first,last,secret);
            foreach(var field in new[]{first,last})
                db.Add(new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""});
            await db.SaveChangesAsync();
            await master.ExecuteAsync("CREATE LOGIN "+principal+" WITH PASSWORD = '"+password+"', CHECK_POLICY=OFF, CHECK_EXPIRATION=OFF");
            loginCreated=true;
            await using(var source=new SqlConnection(admin.ConnectionString))
            {
                await source.OpenAsync();
                await source.ExecuteAsync("""
                    CREATE TABLE dbo.LabPeople(Id int NOT NULL, [Given Name] nvarchar(50) NOT NULL, Surname nvarchar(50) NOT NULL,
                        Secret int NOT NULL, OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL);
                    INSERT dbo.LabPeople VALUES(1,N'علی',N'احمدی',99,@org,0),
                        (2,N'حذف',N'شده',99,@org,1),(3,N'سازمان',N'دیگر',99,@other,0);
                    """,new{org,other=Guid.NewGuid()});
                await source.ExecuteAsync("CREATE USER "+principal+" FOR LOGIN "+principal+"; GRANT SELECT ON OBJECT::dbo.LabPeople TO "+principal);
            }
            var policy=new ReportFieldPolicy(db,external);
            var store=new CustomQueryDraftStore(db,policy,external,config);
            var verifier=new CustomQueryMetadataVerifier(config);
            var service=new QueryReportDesignService(db,new CustomQueryMetadataService(db,store,policy,external,config,verifier),config);
            var handler=new QueryReportDesignHandler(service,store,config,verifier);
            var selection=new QueryReportTableSelection(catalog.GUID,table.GUID,new[]{first.GUID,last.GUID});
            var request=new QueryReportDesignCreateCommand("پرسنل",Guid.Empty,Guid.Empty,Array.Empty<int>(),
                new Dictionary<string,string?>(),selection);
            await Assert.ThrowsAsync<ServiceExeption>(()=>handler.Handle(request with{QueryGuid=Guid.NewGuid()},default));
            await Assert.ThrowsAsync<ServiceExeption>(()=>handler.Handle(request with{TableSource=selection with{FieldGuids=new[]{secret.GUID}}},default));
            await Assert.ThrowsAsync<ServiceExeption>(()=>handler.Handle(request with{TableSource=selection with{FieldGuids=new[]{first.GUID,first.GUID}}},default));
            config["Report:EnableIndependentDatasetDesigns"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>handler.Handle(request,default));
            config["Report:EnableIndependentDatasetDesigns"]="true";
            Assert.Equal(0,await db.CustomQuerySource.CountAsync());
            Assert.Equal(0,await db.QueryReportDesign.CountAsync());
            var design=await handler.Handle(request,default);
            Assert.Equal(new[]{"نام","نام خانوادگی"},design.Columns.Select(c=>c.Label));
            Assert.Equal(new[]{1,2},design.SelectedOrdinals);
            Assert.Equal(1,await db.CustomQuerySource.CountAsync());
            Assert.Equal(1,await db.CustomQueryRevision.CountAsync());
            Assert.Equal(1,await db.QueryReportDesign.CountAsync());
            var pinned=await store.Read(design.QueryGuid,design.RevisionGuid);
            Assert.Empty(pinned.Draft.Parameters);
            Assert.DoesNotContain("Secret",pinned.Draft.Sql);
            var preview=await service.Preview(design.Guid,new Dictionary<string,string?>());
            Assert.Equal(new[]{"علی","احمدی"},Assert.Single(preview.Rows));
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Preview(design.Guid,new Dictionary<string,string?>()));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            var grant=await db.Permission.SingleAsync(p=>p.FieldGuid==first.GUID);
            grant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Preview(design.Guid,new Dictionary<string,string?>()));
        }
        finally
        {
            try{await db.Database.EnsureDeletedAsync();}
            finally{if(loginCreated)await master.ExecuteAsync("DROP LOGIN "+principal);}
        }
    }
}
