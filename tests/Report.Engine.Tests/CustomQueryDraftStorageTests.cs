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

public class CustomQueryDraftStorageTests
{
    [Fact]
    public async Task PersistsVersionsAndEnforcesScopeOnExistingMetadataDatabase()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        var database="Rpt31_"+Guid.NewGuid().ToString("N");
        var connection=new SqlConnectionStringBuilder(cs){InitialCatalog=database,Pooling=false}.ConnectionString;
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        var accessor=new HttpContextAccessor{HttpContext=new DefaultHttpContext()};
        accessor.HttpContext.Connection.RemoteIpAddress=IPAddress.Loopback;
        accessor.HttpContext.Request.Headers.Authorization="Bearer report-local-demo:demo-admin";
        accessor.HttpContext.Request.Headers["UserRole"]="101";
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
        var config=builder.Configuration;
        var org=Guid.NewGuid();var role=DemoIdentityRoles.Roles.Single(r=>r.Code==101).Guid;
        var secondRole=DemoIdentityRoles.Roles.Single(r=>r.Code==102).Guid;
        config["Report:EnableDemoRole"]="true";config["Report:EnableDemoOrganization"]="true";
        config["Report:DemoOrganizationGuid"]=org.ToString();
        config["Report:CustomQueryAuthorRoles:0"]=role.ToString();
        config["Report:CustomQueryAuthorRoles:1"]=secondRole.ToString();
        var external=new ExternalService(accessor,builder.Environment,config);
        CustomQueryDraftStore Store(ApplicationDbContext db)=>new(db,new ReportFieldPolicy(db,external),external,config);
        var catalog=new SqlDatabase{FaName="آزمایشی",EnName=database,CreatedByIP="",LastModifiedByIP=""};
        var category=new ReportCategory{Title="آزمایشی",CreatedByIP="",LastModifiedByIP=""};
        var table=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="آزمایش",EnName="NeverExecuted",
            KeyName="Id",Schema="dbo",CreatedByIP="",LastModifiedByIP=""};
        var field=new Field{TableGUID=table.GUID,Name="شناسه",EnName="Id",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
        var report=new Domain.Entities.Report{Name="گزارش موجود",TargetTableGUID=table.GUID};
        await using var db=new ApplicationDbContext(options,new AuthService(accessor));
        try
        {
            await db.Database.EnsureCreatedAsync();
            db.AddRange(catalog,category,table,field,report);
            foreach(var author in new[]{role,secondRole})
                db.Add(new Permission{FieldGuid=field.GUID,RoleGuid=author,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""});
            await db.SaveChangesAsync();
            // Recreate ONLY the two new tables using the additive upgrade script, leaving existing data intact.
            await using(var con=new SqlConnection(connection))
            {
                await con.OpenAsync();
                await con.ExecuteAsync("DROP TABLE dbo.CustomQueryRevision; DROP TABLE dbo.CustomQuerySource;");
                var script=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-31B-custom-query-storage.sql"));
                await con.ExecuteAsync(script);await con.ExecuteAsync(script);
            }
            var store=Store(db);
            var p=new CustomQueryParameter("@id","شناسه","integer",true,"user");
            var draft=new CustomQueryDraft(1,catalog.GUID,"نسخه اول","SELECT Id FROM dbo.NeverExecuted WHERE Id = @id",new[]{p});
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Create(draft)); // default disabled
            config["Report:EnableCustomQueryDrafts"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Create(draft with{CatalogGuid=Guid.NewGuid()}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Create(draft with{Sql="DELETE FROM dbo.NeverExecuted"}));
            Assert.Empty(await db.CustomQuerySource.AsNoTracking().ToListAsync());
            var first=await store.Create(draft);
            Assert.Equal(1,first.Version);Assert.False(first.ExecutionAllowed);
            Assert.Equal(draft.Sql,first.Draft.Sql);
            Assert.Equal(p,Assert.Single(first.Draft.Parameters));
            var changed=draft with{Title="نسخه دوم",Sql="SELECT Id FROM dbo.NeverExecuted WHERE Id >= @id"};
            var second=await store.Save(first.QueryGuid,first.RevisionGuid,changed);
            Assert.Equal(first.QueryGuid,second.QueryGuid);Assert.NotEqual(first.RevisionGuid,second.RevisionGuid);
            Assert.Equal(2,second.Version);Assert.False(second.ExecutionAllowed);
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Save(first.QueryGuid,first.RevisionGuid,draft));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Save(first.QueryGuid,second.RevisionGuid,draft with{CatalogGuid=Guid.NewGuid()}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Read(first.QueryGuid,Guid.NewGuid()));
            await using(var fresh=new ApplicationDbContext(options,new AuthService(accessor)))
            {
                var old=await Store(fresh).Read(first.QueryGuid,first.RevisionGuid);
                var latest=await Store(fresh).Read(first.QueryGuid);
                Assert.Equal(draft.Sql,old.Draft.Sql);Assert.Equal("نسخه اول",old.Draft.Title);
                Assert.Equal(changed.Sql,latest.Draft.Sql);Assert.Equal(second.RevisionGuid,latest.RevisionGuid);
                Assert.Equal(2,await fresh.CustomQueryRevision.CountAsync());
                Assert.Equal(table.GUID,(await fresh.Report.AsNoTracking().SingleAsync()).TargetTableGUID);
            }
            // Scope remains enforced even for a second author with access to the same catalog.
            accessor.HttpContext.Request.Headers["UserRole"]="102";
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Read(first.QueryGuid));
            accessor.HttpContext.Request.Headers["UserRole"]="101";
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Read(first.QueryGuid));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            config["Report:CustomQueryAuthorRoles:0"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>store.Read(first.QueryGuid));
            config["Report:CustomQueryAuthorRoles:0"]=role.ToString();
            // A tracked stale head in a second context must not create another version 3.
            await using var competing=new ApplicationDbContext(options,new AuthService(accessor));
            _=await competing.CustomQuerySource.SingleAsync(q=>q.GUID==first.QueryGuid);
            var third=await store.Save(first.QueryGuid,second.RevisionGuid,changed with{Title="نسخه سوم"});
            await Assert.ThrowsAsync<ServiceExeption>(()=>Store(competing).Save(first.QueryGuid,second.RevisionGuid,changed with{Title="رقیب"}));
            await using var verify=new ApplicationDbContext(options,new AuthService(accessor));
            Assert.Equal(3,await verify.CustomQueryRevision.CountAsync());
            Assert.Equal(third.RevisionGuid,(await Store(verify).Read(first.QueryGuid)).RevisionGuid);
        }
        finally{await db.Database.EnsureDeletedAsync();}
    }
}
