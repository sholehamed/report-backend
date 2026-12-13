using System.Data;
using System.IO.Compression;
using System.Xml.Linq;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Common.Utility.Security;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Dapper;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Xunit;

namespace Report.Engine.Tests;

public class BaselineHttpSqlTests
{
    [Fact]
    public async Task ActualEndpointsKeepScopedPreviewAndExportsConsistent()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        var readyFile=Environment.GetEnvironmentVariable("REPORT_BROWSER_READY_FILE");
        var doneFile=Environment.GetEnvironmentVariable("REPORT_BROWSER_DONE_FILE");
        var live=!string.IsNullOrWhiteSpace(readyFile)||!string.IsNullOrWhiteSpace(doneFile);
        if(live)
        {
            Assert.False(string.IsNullOrWhiteSpace(readyFile));
            Assert.False(string.IsNullOrWhiteSpace(doneFile));
            Assert.NotEqual(Path.GetFullPath(readyFile!),Path.GetFullPath(doneFile!));
            Assert.False(File.Exists(readyFile)||File.Exists(doneFile));
        }
        // Never use the application's default DB. Each invocation owns a unique database.
        var dbName="Rpt29_"+Guid.NewGuid().ToString("N");
        var connection=new SqlConnectionStringBuilder(cs){InitialCatalog=dbName,Pooling=false}.ConnectionString;
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(connection).Options;
        var org=Guid.NewGuid();var other=Guid.NewGuid();
        var catalog=new SqlDatabase{FaName="کاتالوگ آزمایشی",EnName=dbName,CreatedByIP="",LastModifiedByIP=""};
        var category=new ReportCategory{Title="آزمایشی",CreatedByIP="",LastModifiedByIP=""};
        var source=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="آزمایش‌ها",
            EnName="Rpt29Rows",Schema="dbo",KeyName="Id",CreatedByIP="",LastModifiedByIP=""};
        var field=new Field{TableGUID=source.GUID,Name="شناسه",EnName="Id",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
        var status=new Field{TableGUID=source.GUID,Name="وضعیت",EnName="Status",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
        var report=new Domain.Entities.Report{Name="گزارش آزمایشی",TargetTableGUID=source.GUID};
        var output=new ReportField{ReportGUID=report.GUID,FieldGUID=field.GUID,IsActive=true,Gorder=1};
        var filterField=new ReportField{ReportGUID=report.GUID,FieldGUID=status.GUID,IsActive=false,Gorder=2};
        var filterId=Guid.NewGuid();
        var lookupId=Guid.NewGuid();var chartId=Guid.NewGuid();
        report.ChartsJson=ChartDocument.Write(new(){new(chartId,"شناسه","kpi",null,new(){output.GUID},false,true)});
        report.FilterDesignJson=ReportFilterSql.Write(new FilterDocument(
            new(Guid.NewGuid(),"group","and",null,null,null,new()),
            new(){new(filterId,filterField.GUID,"وضعیت","select","eq",new(){new("0","فعال"),new("1","غیرفعال")}),
                new(lookupId,filterField.GUID,"گزینه‌های وضعیت","select","eq",new(),filterField.GUID)}));
        var role=DemoIdentityRoles.Roles.Single(r=>r.Code==101).Guid;
        var grants=new[]{field,status}.Select(f=>new Permission{FieldGuid=f.GUID,RoleGuid=role,
            OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
        await using var setup=new ApplicationDbContext(options,new AuthService(new HttpContextAccessor()));
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.AddRange(catalog,category,source,field,status,report,output,filterField);
            setup.AddRange(grants);
            await setup.SaveChangesAsync();
            await using(var con=new SqlConnection(connection))
            {
                await con.OpenAsync();
                await con.ExecuteAsync("""
                    CREATE TABLE dbo.Rpt29Rows(Id int PRIMARY KEY, Status int,
                        OrgLocationGUID uniqueidentifier, IsDeleted bit);
                    """);
                await con.ExecuteAsync("""
                    INSERT dbo.Rpt29Rows VALUES(11,0,@org,0),(12,1,@org,0),
                        (91,0,@other,0),(92,0,@org,1),(93,8,@other,0),(94,9,@org,1);
                    """,new{org,other});
                await con.ExecuteAsync("CREATE VIEW dbo.Rpt29View AS SELECT Id, Status, OrgLocationGUID, IsDeleted FROM dbo.Rpt29Rows");
            }

            var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
            builder.Host.UseDefaultServiceProvider(o=>{o.ValidateOnBuild=false;o.ValidateScopes=true;});
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["Report:EnableDemoRole"]="true";
            builder.Configuration["Report:EnableDemoOrganization"]="true";
            builder.Configuration["Report:DemoOrganizationGuid"]=org.ToString();
            builder.AddApplicationServices();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ExternalService>();
            builder.Services.AddDbContext<ApplicationDbContext>(o=>o.UseSqlServer(connection));
            builder.Services.AddScoped<IApplicationDbContext>(sp=>sp.GetRequiredService<ApplicationDbContext>());
            builder.Services.AddScoped<IDbConnection>(_=>new SqlConnection(connection));
            builder.Services.AddScoped<DapperRepository>();
            if(live)builder.Services.AddCors(o=>o.AddPolicy("Rpt29Browser",p=>p.WithOrigins("http://localhost:9876","http://127.0.0.1:9876").AllowAnyHeader().AllowAnyMethod().WithExposedHeaders("Content-Disposition")));
            await using(var app=builder.Build())
            {
                // Test-only mapping of expected service exceptions; no production startup/auth override.
                app.Use(async (context,next)=>{
                    try{await next(context);}
                    catch(ServiceExeption){context.Response.StatusCode=400;}
                });
                if(live)app.UseCors("Rpt29Browser");
                new global::Web.Endpoints.Table().Map(app);
                new global::Web.Endpoints.Report().Map(app);
                await app.StartAsync();
                using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
                http.DefaultRequestHeaders.Add("Authorization","Bearer report-local-demo:demo-admin");
                http.DefaultRequestHeaders.Add("UserRole","101");

                foreach(var name in new[]{"Rpt29Rows","Rpt29View"})
                {
                    var inspect=await http.GetFromJsonAsync<SqlSourceInfo>($"/Report/Table/InspectSource?sqlDatabaseGUID={catalog.GUID}&schema=dbo&name={name}");
                    Assert.NotNull(inspect);
                    Assert.Equal(name=="Rpt29Rows"?"Table":"View",inspect.ObjectType);
                    Assert.Contains(inspect.Columns,c=>c.ColumnName=="Id");
                }
                var catalogs=await http.GetFromJsonAsync<List<DesignerItem>>("/Report/Report/Designer/Catalogs");
                Assert.Equal(catalog.GUID,Assert.Single(catalogs!).Guid);
                var sources=await http.GetFromJsonAsync<List<DesignerItem>>($"/Report/Report/Designer/Sources/{catalog.GUID}");
                Assert.Equal(source.GUID,Assert.Single(sources!).Guid);

                var filters=new[]{new RuntimeValue(filterId,new(){"0"})};
                var root="/Report/Report";
                using var preview=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters});
                preview.EnsureSuccessStatusCode();
                using var body=JsonDocument.Parse(await preview.Content.ReadAsStringAsync());
                var data=body.RootElement.GetProperty("data");
                Assert.Equal(1,body.RootElement.GetProperty("totalCount").GetInt32());
                var alias=OutputColumnDocument.Alias(output.GUID);
                Assert.Equal(11,Assert.Single(data.EnumerateArray()).GetProperty(alias).GetInt32());
                Assert.Equal(alias,Assert.Single(body.RootElement.GetProperty("columns").EnumerateArray()).GetProperty("name").GetString());

                var lookup=await http.GetFromJsonAsync<LookupPage>($"{root}/Filters/{report.GUID}/{lookupId}/Options");
                Assert.Equal(new[]{"0","1"},lookup!.Options.Select(o=>o.Value).OrderBy(v=>v).ToArray());
                Assert.Equal(new[]{"0","1"},lookup.Options.Select(o=>o.Label).OrderBy(v=>v).ToArray());
                using var chartResponse=await http.PostAsJsonAsync($"{root}/Charts/{report.GUID}",new{chartGuid=chartId,filters});
                chartResponse.EnsureSuccessStatusCode();
                var chart=Assert.Single((await chartResponse.Content.ReadFromJsonAsync<List<ChartData>>())!);
                Assert.Null(chart.Error);
                Assert.Equal(11d,Assert.Single(Assert.Single(chart.Series).Values)!.Value);
                using var xlsx=await http.PostAsJsonAsync($"{root}/Export/{report.GUID}/xlsx",new{filters});
                xlsx.EnsureSuccessStatusCode();
                using(var zip=new ZipArchive(new MemoryStream(await xlsx.Content.ReadAsByteArrayAsync()),ZipArchiveMode.Read))
                {
                    using var sheet=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
                    var xml=XDocument.Load(sheet);
                    XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    Assert.Equal(new[]{"11"},xml.Descendants(ns+"v").Select(v=>v.Value).ToArray());
                }

                using var csv=await http.PostAsJsonAsync($"{root}/Export/{report.GUID}/csv",new{filters});
                csv.EnsureSuccessStatusCode();
                var csvText=await csv.Content.ReadAsStringAsync();
                Assert.Contains("11",csvText);Assert.DoesNotContain("91",csvText);Assert.DoesNotContain("92",csvText);
                using var pdf=await http.PostAsJsonAsync($"{root}/ExportPdfData/{report.GUID}",new{filters});
                pdf.EnsureSuccessStatusCode();
                var pdfData=await pdf.Content.ReadFromJsonAsync<ExportPdfData>();
                Assert.Equal("11",Assert.Single(Assert.Single(pdfData!.Rows)));

                var forged=new[]{new RuntimeValue(filterId,new(){"99"})};
                using var invalid=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters=forged});
                Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","107");
                var restricted=await http.GetFromJsonAsync<List<DesignerItem>>($"{root}/Designer/Sources/{catalog.GUID}");
                Assert.Empty(restricted!);
                using var denied=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters});
                Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using var deniedLookup=await http.GetAsync($"{root}/Filters/{report.GUID}/{lookupId}/Options");
                Assert.Equal(HttpStatusCode.BadRequest,deniedLookup.StatusCode);
                if(live)
                {
                    var json=JsonSerializer.Serialize(new{baseUrl=app.Urls.Single(),reportId=report.GUID,filterId,lookupId,chartId});
                    await File.WriteAllTextAsync(readyFile!+".tmp",json);
                    File.Move(readyFile!+".tmp",readyFile!);
                    using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(8));
                    while(!File.Exists(doneFile!))await Task.Delay(200,timeout.Token);
                    Assert.Equal("success",(await File.ReadAllTextAsync(doneFile!)).Trim());
                }
                await app.StopAsync();
            }
        }
        finally
        {
            // The context points only to the uniquely named fixture DB.
            await setup.Database.EnsureDeletedAsync();
        }
    }
}
