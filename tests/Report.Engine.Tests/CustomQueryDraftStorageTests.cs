using System.Net;
using System.Net.Http.Json;
using System.Data;
using System.Collections.Concurrent;
using Application.Common.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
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
            // EnsureCreated includes newer dependent tables. Rewind only the custom-query
            // schema in this disposable database, then replay upgrades in dependency order.
            // Legacy report metadata and its seeded data remain intact.
            await using(var con=new SqlConnection(connection))
            {
                await con.OpenAsync();
                await con.ExecuteAsync("DROP TABLE dbo.IndependentReportLayout; DROP TABLE dbo.IndependentReportDataset; DROP TABLE dbo.IndependentReportDesign; DROP TABLE dbo.ReportParameterProfile; DROP TABLE dbo.ComposedReportDesign; DROP TABLE dbo.QueryReportDesign; DROP TABLE dbo.CustomQueryRevision; DROP TABLE dbo.CustomQuerySource;");
                var script=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-31B-custom-query-storage.sql"));
                await con.ExecuteAsync(script);await con.ExecuteAsync(script);
                var designUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-32A-query-report-design.sql"));
                await con.ExecuteAsync(designUpgrade);await con.ExecuteAsync(designUpgrade);
                var compositionUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-32C3-composed-report-design.sql"));
                await con.ExecuteAsync(compositionUpgrade);await con.ExecuteAsync(compositionUpgrade);
                var parameterUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-33B1-parameter-profile.sql"));
                await con.ExecuteAsync(parameterUpgrade);await con.ExecuteAsync(parameterUpgrade);
                var independentUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-35C3-independent-report.sql"));
                await con.ExecuteAsync(independentUpgrade);await con.ExecuteAsync(independentUpgrade);
                var layoutUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36D1-independent-layout.sql"));
                await con.ExecuteAsync(layoutUpgrade);await con.ExecuteAsync(layoutUpgrade);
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

            // The very same metadata database is now accessed through actual Kestrel routes.
            var log=new CapturingLoggerProvider();
            builder.Logging.ClearProviders();builder.Logging.AddProvider(log);
            builder.Host.UseDefaultServiceProvider(o=>{o.ValidateOnBuild=false;o.ValidateScopes=true;});
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddApplicationServices();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ExternalService>();
            builder.Services.AddDbContext<ApplicationDbContext>(o=>o.UseSqlServer(connection));
            builder.Services.AddScoped<IApplicationDbContext>(sp=>sp.GetRequiredService<ApplicationDbContext>());
            builder.Services.AddScoped<IDbConnection>(_=>new SqlConnection(connection));
            builder.Services.AddScoped<DapperRepository>();
            config["Report:EnableCustomQueryDrafts"]="false";
            await using(var app=builder.Build())
            {
                new global::Web.Endpoints.Report().Map(app);
                await app.StartAsync();
                using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
                http.DefaultRequestHeaders.Add("Authorization","Bearer report-local-demo:demo-admin");
                http.DefaultRequestHeaders.Add("UserRole","101");
                const string root="/Report/Report/Designer/CustomQueries";
                var access=await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access");
                Assert.False(access!.CanAuthor);Assert.False(access.ExecutionAllowed);
                using(var disabled=await http.PostAsJsonAsync(root,draft))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableCustomQueryDrafts"]="true";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanAuthor);

                const string sensitiveMarker="RPT31_DRAFT_BODY_MUST_NOT_BE_LOGGED_72B";
                var httpDraft=draft with{Title="پیش‌نویس API",Sql=draft.Sql+" -- "+sensitiveMarker,
                    OutputLabels=new[]{new CustomQueryOutputLabel(1,"Id","شناسه آزمایش")}};
                using(var analyzed=await http.PostAsJsonAsync(root+"/Analyze",httpDraft))
                {
                    analyzed.EnsureSuccessStatusCode();Assert.True(analyzed.Headers.CacheControl!.NoStore);
                    var analysis=await analyzed.Content.ReadFromJsonAsync<QueryDraftAnalysis>();
                    Assert.True(analysis!.StructurallyValid);Assert.False(analysis.ExecutionAllowed);
                    Assert.True(analysis.OutputInspection!.Complete);Assert.False(analysis.OutputInspection.MetadataVerified);
                    Assert.Equal("Id",Assert.Single(analysis.OutputInspection.Columns).Name);
                }
                using(var invalid=await http.PostAsJsonAsync(root,httpDraft with{Sql="DELETE FROM dbo.NeverExecuted -- "+sensitiveMarker}))
                {
                    Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
                    Assert.True(invalid.Headers.CacheControl!.NoStore);
                    Assert.DoesNotContain(sensitiveMarker,await invalid.Content.ReadAsStringAsync());
                }
                using(var unknownCatalog=await http.PostAsJsonAsync(root+"/Analyze",httpDraft with{CatalogGuid=Guid.NewGuid()}))
                    Assert.Equal(HttpStatusCode.BadRequest,unknownCatalog.StatusCode);

                CustomQueryDraftSnapshot created;
                using(var create=await http.PostAsJsonAsync(root,httpDraft))
                {
                    create.EnsureSuccessStatusCode();
                    Assert.True(create.Headers.CacheControl!.NoStore);
                    created=(await create.Content.ReadFromJsonAsync<CustomQueryDraftSnapshot>())!;
                    Assert.Equal(1,created.Version);Assert.False(created.ExecutionAllowed);
                    Assert.Equal(httpDraft.Sql,created.Draft.Sql);
                }
                using(var listing=await http.GetAsync(root+$"/Catalog/{catalog.GUID}?page=1"))
                {
                    listing.EnsureSuccessStatusCode();Assert.True(listing.Headers.CacheControl!.NoStore);
                    var json=await listing.Content.ReadAsStringAsync();
                    Assert.DoesNotContain(sensitiveMarker,json);Assert.DoesNotContain("draftJson",json);
                    var page=System.Text.Json.JsonSerializer.Deserialize<CustomQueryDraftPage>(json,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                    Assert.Equal(2,page!.Items.Count);Assert.False(page.HasMore);
                    Assert.Contains(page.Items,item=>item.QueryGuid==created.QueryGuid&&item.Title=="پیش‌نویس API");
                }
                var saveCommand=new CustomQuerySaveCommand(created.QueryGuid,created.RevisionGuid,httpDraft with{Title="نسخه API دوم",OutputLabels=new[]{new CustomQueryOutputLabel(1,"Id","شناسه جدید")}});
                CustomQueryDraftSnapshot saved;
                using(var save=await http.PutAsJsonAsync(root,saveCommand))
                {
                    save.EnsureSuccessStatusCode();
                    saved=(await save.Content.ReadFromJsonAsync<CustomQueryDraftSnapshot>())!;
                    Assert.Equal(2,saved.Version);
                }
                using(var stale=await http.PutAsJsonAsync(root,saveCommand))
                    Assert.Equal(HttpStatusCode.BadRequest,stale.StatusCode);
                var latestHttp=await http.GetFromJsonAsync<CustomQueryDraftSnapshot>(root+$"/{created.QueryGuid}");
                var oldHttp=await http.GetFromJsonAsync<CustomQueryDraftSnapshot>(root+$"/{created.QueryGuid}?revisionGuid={created.RevisionGuid}");
                Assert.Equal(saved.RevisionGuid,latestHttp!.RevisionGuid);
                Assert.Equal(created.RevisionGuid,oldHttp!.RevisionGuid);Assert.Equal("پیش‌نویس API",oldHttp.Draft.Title);
                Assert.Equal("شناسه آزمایش",Assert.Single(oldHttp.Draft.OutputLabels!).Label);
                Assert.Equal("شناسه جدید",Assert.Single(latestHttp.Draft.OutputLabels!).Label);
                using(var badLabels=await http.PostAsJsonAsync(root,httpDraft with{OutputLabels=new[]{new CustomQueryOutputLabel(1,"Wrong","عنوان")}}))
                    Assert.Equal(HttpStatusCode.BadRequest,badLabels.StatusCode);
                using(var history=await http.GetAsync(root+$"/{created.QueryGuid}/History?page=1"))
                {
                    history.EnsureSuccessStatusCode();
                    var json=await history.Content.ReadAsStringAsync();Assert.DoesNotContain(sensitiveMarker,json);
                    var page=System.Text.Json.JsonSerializer.Deserialize<CustomQueryDraftPage>(json,new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
                    Assert.Equal(new[]{2,1},page!.Items.Select(x=>x.Version));
                }
                using(var invalidPage=await http.GetAsync(root+$"/{created.QueryGuid}/History?page=0"))
                    Assert.Equal(HttpStatusCode.BadRequest,invalidPage.StatusCode);
                using(var wrongRevision=await http.GetAsync(root+$"/{created.QueryGuid}?revisionGuid={first.RevisionGuid}"))
                    Assert.Equal(HttpStatusCode.BadRequest,wrongRevision.StatusCode);
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanAuthor);
                Assert.Empty((await http.GetFromJsonAsync<CustomQueryDraftPage>(root+$"/Catalog/{catalog.GUID}"))!.Items);
                using(var denied=await http.GetAsync(root+$"/{created.QueryGuid}"))
                using(var nonexistent=await http.GetAsync(root+$"/{Guid.NewGuid()}"))
                {
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                    Assert.Equal(await nonexistent.Content.ReadAsStringAsync(),await denied.Content.ReadAsStringAsync());
                }
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                Assert.Empty((await http.GetFromJsonAsync<CustomQueryDraftPage>(root+$"/Catalog/{catalog.GUID}"))!.Items);
                using(var denied=await http.GetAsync(root+$"/{created.QueryGuid}/History"))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","107");
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanAuthor);
                using(var denied=await http.PostAsJsonAsync(root+"/Analyze",httpDraft))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                Assert.DoesNotContain(log.Messages,m=>m.Contains(sensitiveMarker,StringComparison.Ordinal));
                await app.StopAsync();
            }
        }
        finally{await db.Database.EnsureDeletedAsync();}
    }

    private sealed class CapturingLoggerProvider : ILoggerProvider
    {
        public ConcurrentQueue<string> Messages {get;}=new();
        public ILogger CreateLogger(string categoryName)=>new Capture(Messages);
        public void Dispose(){}
        private sealed class Capture(ConcurrentQueue<string> messages):ILogger
        {
            public IDisposable? BeginScope<TState>(TState state) where TState:notnull=>null;
            public bool IsEnabled(LogLevel logLevel)=>true;
            public void Log<TState>(LogLevel logLevel,EventId eventId,TState state,Exception? exception,Func<TState,Exception?,string> formatter)
            {
                messages.Enqueue(formatter(state,exception));
                if(exception!=null)messages.Enqueue(exception.ToString());
                if(state is IEnumerable<KeyValuePair<string,object?>> properties)
                    foreach(var property in properties)messages.Enqueue(property.Value?.ToString()??"");
            }
        }
    }
}
