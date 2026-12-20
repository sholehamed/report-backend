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
    // HTTP contract fixture only; actual glyph loading is covered by the real browser font fixture.
    private sealed class FixturePrintFontRegistry:IIndependentPrintFontRegistry
    {
        public PrintFontAsset Asset{get;}
        public FixturePrintFontRegistry()
        {
            var regular=new byte[48];var bold=new byte[48];
            "wOF2"u8.CopyTo(regular);"wOF2"u8.CopyTo(bold);bold[4]=1;
            Asset=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","فونت آزمون",new IndependentPrintFont(regular,bold));
        }
        public IReadOnlyList<PrintFontDescriptor> List()=>new[]{Asset.Descriptor};
        public PrintFontAsset Resolve(PrintFontReference reference)
        {
            IndependentPrintFontRegistryContract.RequireMatch(reference,Asset);
            return Asset;
        }
        public PrintFontAsset Default()=>Asset;
    }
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
        var hiddenField=new Field{TableGUID=source.GUID,Name="فیلد محرمانه",EnName="OrgLocationGUID",FieldType="uniqueidentifier",CreatedByIP="",LastModifiedByIP=""};
        var missingField=new Field{TableGUID=source.GUID,Name="فیلد قدیمی",EnName="RemovedPhysicalField",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
        var filterId=Guid.NewGuid();
        var lookupId=Guid.NewGuid();var chartId=Guid.NewGuid();
        report.ChartsJson=ChartDocument.Write(new(){new(chartId,"شناسه","kpi",null,new(){output.GUID},false,true)});
        report.FilterDesignJson=ReportFilterSql.Write(new FilterDocument(
            new(Guid.NewGuid(),"group","and",null,null,null,new()),
            new(){new(filterId,filterField.GUID,"وضعیت","select","eq",new(){new("0","فعال"),new("1","غیرفعال")}),
                new(lookupId,filterField.GUID,"گزینه‌های وضعیت","select","eq",new(),filterField.GUID)}));
        // A separate report exercises the designer without changing the existing live-browser fixture.
        var relatedSource=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="نتایج مرتبط",
            EnName="Rpt29RelatedView",Schema="dbo",KeyName="RowId",CreatedByIP="",LastModifiedByIP=""};
        var relatedKey=new Field{TableGUID=relatedSource.GUID,Name="شناسه آزمایش",EnName="RootId",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
        var relatedRank=new Field{TableGUID=relatedSource.GUID,Name="رتبه",EnName="RankCode",FieldType="nvarchar",CreatedByIP="",LastModifiedByIP=""};
        var joinedReport=new Domain.Entities.Report{Name="گزارش مرتبط",TargetTableGUID=source.GUID};
        var join=new ReportTable{ReportGUID=joinedReport.GUID,ChildTableGUID=source.GUID,ParentTableGUID=relatedSource.GUID,
            ChildColumnName="Id",ParentColumnName="RootId",ChildTableAlias=source.EnName,ParentTableAlias="related_instance",Level=2};
        var joinedRoot=new ReportField{ReportGUID=joinedReport.GUID,FieldGUID=field.GUID,IsActive=true,Gorder=1};
        var joinedKey=new ReportField{ReportGUID=joinedReport.GUID,ReportTableGUID=join.GUID,FieldGUID=relatedKey.GUID,IsActive=false,Gorder=2};
        var joinedRank=new ReportField{ReportGUID=joinedReport.GUID,ReportTableGUID=join.GUID,FieldGUID=relatedRank.GUID,IsActive=true,Gorder=3};
        var role=DemoIdentityRoles.Roles.Single(r=>r.Code==101).Guid;
        var grants=new[]{field,status,relatedKey,relatedRank,missingField}.Select(f=>new Permission{FieldGuid=f.GUID,RoleGuid=role,
            OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
        await using var setup=new ApplicationDbContext(options,new AuthService(new HttpContextAccessor()));
        try
        {
            await setup.Database.EnsureCreatedAsync();
            setup.AddRange(catalog,category,source,field,status,report,output,filterField);
            setup.AddRange(relatedSource,relatedKey,relatedRank,joinedReport,join,joinedRoot,joinedKey,joinedRank);
            setup.AddRange(hiddenField,missingField);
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
                await con.ExecuteAsync("""
                    CREATE TABLE dbo.Rpt29Related(RowId int PRIMARY KEY, RootId int, RankCode nvarchar(10),
                        OrgLocationGUID uniqueidentifier, IsDeleted bit);
                    """);
                await con.ExecuteAsync("""
                    INSERT dbo.Rpt29Related VALUES(1,11,N'2',@org,0),(2,11,N'10',@org,0),
                        (3,11,N'99',@other,0),(4,11,N'98',@org,1),(5,12,N'97',@other,0);
                    """,new{org,other});
                await con.ExecuteAsync("CREATE VIEW dbo.Rpt29RelatedView AS SELECT RowId,RootId,RankCode,OrgLocationGUID,IsDeleted FROM dbo.Rpt29Related");
            }

            var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Development"});
            builder.Host.UseDefaultServiceProvider(o=>{o.ValidateOnBuild=false;o.ValidateScopes=true;});
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.Configuration["Report:EnableDemoRole"]="true";
            builder.Configuration["Report:EnableDemoOrganization"]="true";
            builder.Configuration["Report:DemoOrganizationGuid"]=org.ToString();
            builder.AddApplicationServices();
            var fontRegistry=new FixturePrintFontRegistry();
            builder.Services.AddSingleton<IIndependentPrintFontRegistry>(fontRegistry);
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
                Assert.Equal(2,sources!.Count);
                Assert.Contains(sources,x=>x.Guid==source.GUID);
                Assert.Contains(sources,x=>x.Guid==relatedSource.GUID);

                var descriptorUrl="/Report/Report/Designer/SourceDescriptor";
                var tableDescriptor=await http.GetFromJsonAsync<SemanticSourceDescriptor>($"{descriptorUrl}/{source.GUID}");
                Assert.Equal(1,tableDescriptor!.ContractVersion);
                Assert.Equal("table",tableDescriptor.Kind);
                Assert.Equal(source.GUID,tableDescriptor.Guid);
                Assert.Equal("آزمایش‌ها",tableDescriptor.Name);
                Assert.Equal(3,tableDescriptor.Fields.Count);
                var idField=Assert.Single(tableDescriptor.Fields.Where(x=>x.Guid==field.GUID));
                Assert.Equal("number",idField.FieldType);
                Assert.True(idField.Available);
                Assert.Equal(false,idField.Nullable);
                var statusDescriptor=Assert.Single(tableDescriptor.Fields.Where(x=>x.Guid==status.GUID));
                Assert.Equal(true,statusDescriptor.Nullable);
                var drift=Assert.Single(tableDescriptor.Fields.Where(x=>x.Guid==missingField.GUID));
                Assert.False(drift.Available);
                Assert.Null(drift.Nullable);
                Assert.Equal("other",drift.FieldType);
                var semanticJson=JsonSerializer.Serialize(tableDescriptor);
                Assert.DoesNotContain("Rpt29Rows",semanticJson);
                Assert.DoesNotContain("OrgLocationGUID",semanticJson);
                Assert.DoesNotContain("RemovedPhysicalField",semanticJson);
                Assert.DoesNotContain(hiddenField.GUID.ToString(),semanticJson);
                var viewDescriptor=await http.GetFromJsonAsync<SemanticSourceDescriptor>($"{descriptorUrl}/{relatedSource.GUID}");
                Assert.Equal("view",viewDescriptor!.Kind);
                Assert.Equal(2,viewDescriptor.Fields.Count);
                Assert.Equal("text",Assert.Single(viewDescriptor.Fields.Where(x=>x.Guid==relatedRank.GUID)).FieldType);
                using var unknownSource=await http.GetAsync($"{descriptorUrl}/{Guid.NewGuid()}");
                Assert.Equal(HttpStatusCode.BadRequest,unknownSource.StatusCode);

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
                Assert.Null(pdfData.Charts);
                using(var chartsPdf=await http.PostAsJsonAsync($"{root}/ExportPdfData/{report.GUID}",new{filters,includeCharts=true}))
                {
                    chartsPdf.EnsureSuccessStatusCode();
                    var projected=Assert.Single((await chartsPdf.Content.ReadFromJsonAsync<ExportPdfData>())!.Charts!);
                    Assert.Equal(chartId,projected.Definition.Guid);Assert.Null(projected.Error);
                    Assert.Equal(11d,Assert.Single(Assert.Single(projected.Series).Values)!.Value);
                }

                // Real HTTP saves, with a stale revision rejected on both documents.
                var designerUrl=root+"/Designer/Output";
                var graph=await http.GetFromJsonAsync<DesignerOutput>($"{designerUrl}/{joinedReport.GUID}");
                Assert.Equal(2,graph!.Nodes.Count);
                Assert.Contains(graph.Nodes,n=>n.Guid==join.GUID&&n.SourceTitle=="نتایج مرتبط");
                Assert.DoesNotContain("Rpt29RelatedView",JsonSerializer.Serialize(graph));
                var settingsUrl=root+"/Designer/Settings";
                var settings=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}");
                var fontReference=fontRegistry.Asset.Descriptor.Reference;
                var catalogDto=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}?includePrintFonts=true");
                Assert.Equal(fontReference,Assert.Single(catalogDto!.PrintFonts!).Reference);
                var fontDto=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}?fontFamilyId={fontReference.FamilyId}&fontVersionId={fontReference.VersionId}");
                Assert.Equal(fontReference,fontDto!.PrintFont!.Descriptor.Reference);
                Assert.Equal(fontRegistry.Asset.Font.RegularBase64,fontDto.PrintFont.Font.RegularBase64);
                var printTemplate=new ReportPrintTemplate("A4","portrait",10,"آمار آزمون","دانشگاه","واحد آمار","#176e69",true,true,
                    new ReportPrintLayout("center","right","left","right",28,18,"#153d40","data:image/png;base64,iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAQAAAC1HAwCAAAAC0lEQVR42mP8/x8AAwMCAO+a6S0AAAAASUVORK5CYII="),"after",fontReference,
                    new ReportPrintPlacement(45,18,new ReportPrintBlock[]{new("logo",0,0,22,100),new("title",24,0,76,40),
                        new("header",24,42,76,28),new("summary",24,72,76,28),new("footer",0,0,70,100),new("pageNumber",72,0,28,100)}),
                    new ReportExcelTemplate("#112233","#eaf2f4","Tahoma",13,26,40,true,true,true,true,true,true,"عنوان اکسل"));
                void AssertPrintTemplate(ReportPrintTemplate? actual)
                {
                    Assert.NotNull(actual);
                    Assert.Equal(printTemplate with{ElementPlacement=null},actual! with{ElementPlacement=null});
                    Assert.Equal(printTemplate.ElementPlacement!.HeaderHeightMm,actual!.ElementPlacement!.HeaderHeightMm);
                    Assert.Equal(printTemplate.ElementPlacement.FooterHeightMm,actual.ElementPlacement.FooterHeightMm);
                    Assert.Equal(printTemplate.ElementPlacement.Blocks.ToArray(),actual.ElementPlacement.Blocks.ToArray());
                }
                var printSave=new SaveDesignerSettingsCommand(joinedReport.GUID,settings!.Revision,null,null,null,
                    PrintTemplateUpdate:new(false,printTemplate));
                using(var unknownFont=await http.PutAsJsonAsync(settingsUrl,printSave with{PrintTemplateUpdate=new(false,printTemplate with{Font=fontReference with{VersionId=new string('f',64)}})}))
                    Assert.Equal(HttpStatusCode.BadRequest,unknownFont.StatusCode);
                using(var invalidPlacement=await http.PutAsJsonAsync(settingsUrl,printSave with{PrintTemplateUpdate=new(false,
                    printTemplate with{ElementPlacement=printTemplate.ElementPlacement! with{HeaderHeightMm=100}})}))
                    Assert.Equal(HttpStatusCode.BadRequest,invalidPlacement.StatusCode);
                using(var invalidExcel=await http.PutAsJsonAsync(settingsUrl,printSave with{PrintTemplateUpdate=new(false,
                    printTemplate with{Excel=printTemplate.Excel! with{FontSize=99}})}))
                    Assert.Equal(HttpStatusCode.BadRequest,invalidExcel.StatusCode);
                using(var templateSaved=await http.PutAsJsonAsync(settingsUrl,printSave))
                {
                    templateSaved.EnsureSuccessStatusCode();
                    settings=await templateSaved.Content.ReadFromJsonAsync<DesignerSettingsDto>();
                    AssertPrintTemplate(settings!.Settings.PrintTemplate);
                }
                using(var staleTemplate=await http.PutAsJsonAsync(settingsUrl,printSave))
                    Assert.Equal(HttpStatusCode.BadRequest,staleTemplate.StatusCode);
                using(var templatePdf=await http.PostAsJsonAsync($"{root}/ExportPdfData/{joinedReport.GUID}",new{filters=Array.Empty<RuntimeValue>()}))
                {
                    templatePdf.EnsureSuccessStatusCode();
                    var printed=(await templatePdf.Content.ReadFromJsonAsync<ExportPdfData>())!;
                    AssertPrintTemplate(printed.PrintTemplate);
                    Assert.Equal(fontReference,printed.PrintFont!.Descriptor.Reference);
                }
                using(var ordinaryExcel=await http.PostAsJsonAsync($"{root}/Export/{joinedReport.GUID}/xlsx",new{filters=Array.Empty<RuntimeValue>()}))
                {
                    ordinaryExcel.EnsureSuccessStatusCode();
                    using var zip=new ZipArchive(await ordinaryExcel.Content.ReadAsStreamAsync());
                    using var part=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
                    var xml=XDocument.Load(part);XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    Assert.Equal("عنوان اکسل",xml.Descendants(ns+"c").First().Value);
                    Assert.Equal("2",(string?)xml.Descendants(ns+"pane").Single().Attribute("ySplit"));
                    Assert.Contains("A2:",(string)xml.Descendants(ns+"autoFilter").Single().Attribute("ref")!);
                }
                using var settingsSaved=await http.PutAsJsonAsync(settingsUrl,new SaveDesignerSettingsCommand(joinedReport.GUID,
                    settings!.Revision,new(){[join.GUID]=new(350,20,400,300)},join.GUID,"left"));
                settingsSaved.EnsureSuccessStatusCode();
                var selectionUrl=root+"/Designer/RelatedSelection";
                var selection=await http.GetFromJsonAsync<RelatedSelectionDto>($"{selectionUrl}/{joinedReport.GUID}/{join.GUID}");
                var top=new RelatedSelection(1,new(){new(joinedRank.GUID,"desc",new(){new("toInteger",new())})},new());
                var topCommand=new SaveRelatedSelectionCommand(joinedReport.GUID,join.GUID,selection!.Revision,top);
                using var topSaved=await http.PutAsJsonAsync(selectionUrl,topCommand);
                topSaved.EnsureSuccessStatusCode();
                using var staleTop=await http.PutAsJsonAsync(selectionUrl,topCommand);
                Assert.Equal(HttpStatusCode.BadRequest,staleTop.StatusCode);
                var reloaded=await http.GetFromJsonAsync<RelatedSelectionDto>($"{selectionUrl}/{joinedReport.GUID}/{join.GUID}");
                Assert.Equal(1,reloaded!.Selection.Limit);
                Assert.Equal("toInteger",Assert.Single(Assert.Single(reloaded.Selection.Sort).Transformations!).Function);
                var savedSettings=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}");
                Assert.Equal("left",savedSettings!.Settings.JoinModes[join.GUID]);
                Assert.Equal(400d,savedSettings.Settings.Positions[join.GUID].Width);
                Assert.Equal(1,savedSettings.RelatedSummary![join.GUID].Limit);
                AssertPrintTemplate(savedSettings.Settings.PrintTemplate);

                async Task<JsonDocument> ReadJoined()
                {
                    using var response=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=25});
                    response.EnsureSuccessStatusCode();
                    return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                }
                using(var joined=await ReadJoined())
                {
                    var records=joined.RootElement.GetProperty("data").EnumerateArray().ToArray();
                    Assert.Equal(2,records.Length);
                    var byId=records.ToDictionary(r=>r.GetProperty(OutputColumnDocument.Alias(joinedRoot.GUID)).GetInt32());
                    Assert.Equal("10",byId[11].GetProperty(OutputColumnDocument.Alias(joinedRank.GUID)).GetString());
                    Assert.Equal(JsonValueKind.Null,byId[12].GetProperty(OutputColumnDocument.Alias(joinedRank.GUID)).ValueKind);
                }
                var idColumn=new OutputColumnDefinition(Guid.NewGuid(),joinedRoot.GUID,"raw","شناسه",null);
                var rankColumn=new OutputColumnDefinition(Guid.NewGuid(),joinedRank.GUID,"raw","رتبه عددی",null,
                    Transformations:new(){new("toInteger",new())});
                var caseColumn=new OutputColumnDefinition(Guid.NewGuid(),joinedRoot.GUID,"raw","وضعیت نتیجه",
                    new FieldCase(new[]{new CaseBranch("eq","11","دارای نتیجه")},"بدون نتیجه"));
                var outputCommand=new SaveDesignerOutputCommand(joinedReport.GUID,graph.Revision,new(){idColumn,rankColumn,caseColumn});
                using var outputSaved=await http.PutAsJsonAsync(designerUrl,outputCommand);
                outputSaved.EnsureSuccessStatusCode();
                using var staleOutput=await http.PutAsJsonAsync(designerUrl,outputCommand);
                Assert.Equal(HttpStatusCode.BadRequest,staleOutput.StatusCode);
                var savedOutput=await http.GetFromJsonAsync<DesignerOutput>($"{designerUrl}/{joinedReport.GUID}");
                Assert.Equal(new[]{idColumn.Guid,rankColumn.Guid,caseColumn.Guid},savedOutput!.Columns.Select(x=>x.Guid));
                using(var joined=await ReadJoined())
                {
                    var records=joined.RootElement.GetProperty("data").EnumerateArray().ToDictionary(r=>r.GetProperty(OutputColumnDocument.Alias(idColumn.Guid)).GetInt32());
                    Assert.Equal(10,records[11].GetProperty(OutputColumnDocument.Alias(rankColumn.Guid)).GetInt32());
                    Assert.Equal("دارای نتیجه",records[11].GetProperty(OutputColumnDocument.Alias(caseColumn.Guid)).GetString());
                    Assert.Equal("بدون نتیجه",records[12].GetProperty(OutputColumnDocument.Alias(caseColumn.Guid)).GetString());
                }
                // Pivot is computed over the complete authorized joined/view result, not page 1.
                var pivotRequest=new LegacyPivotRequest(new[]{idColumn.Guid},new[]{caseColumn.Guid},new[]{
                    new LegacyPivotMeasure(Guid.NewGuid(),"تعداد","countRows"),new LegacyPivotMeasure(Guid.NewGuid(),"مجموع","sum",rankColumn.Guid)});
                using(var pivotResponse=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,pivot=pivotRequest}))
                {
                    pivotResponse.EnsureSuccessStatusCode();
                    var actual=(await pivotResponse.Content.ReadFromJsonAsync<ReportPreviewDto>())!;
                    Assert.Empty(actual.Data);
                    Assert.Equal(2,actual.TotalCount);
                    Assert.NotNull(actual.Pivot);
                    Assert.Equal(2,actual.Pivot!.SourceRows);
                    Assert.Equal(new[]{"2","10"},actual.Pivot.GrandTotals);
                    Assert.Equal(2,actual.Pivot.Rows.Count);
                    Assert.Equal(2,actual.Pivot.Columns.Count);
                }
                using(var forgedPivot=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{
                    pageNumber=1,pageSize=1,pivot=pivotRequest with{RowOutputGuids=new[]{joinedKey.GUID}}}))
                    Assert.Equal(HttpStatusCode.BadRequest,forgedPivot.StatusCode);
                using(var normal=await ReadJoined())
                {
                    Assert.False(normal.RootElement.TryGetProperty("pivot",out _));
                    Assert.Equal(2,normal.RootElement.GetProperty("data").GetArrayLength());
                }
                // Persist only the validated definition and export the saved version using current filters.
                string pivotRevision;
                using(var normal=await ReadJoined())
                    pivotRevision=normal.RootElement.GetProperty("pivotRevision").GetString()!;
                var savePivotCommand=new SaveDesignerSettingsCommand(joinedReport.GUID,pivotRevision,null,null,null,new LegacyPivotUpdate(false,pivotRequest));
                using var pivotSavedResponse=await http.PutAsJsonAsync(settingsUrl,savePivotCommand);
                pivotSavedResponse.EnsureSuccessStatusCode();
                var persistedPivot=(await pivotSavedResponse.Content.ReadFromJsonAsync<DesignerSettingsDto>())!;
                Assert.NotNull(persistedPivot.SavedPivot);
                Assert.NotEqual(pivotRevision,persistedPivot.Revision);
                using var stalePivotSave=await http.PutAsJsonAsync(settingsUrl,savePivotCommand);
                Assert.Equal(HttpStatusCode.BadRequest,stalePivotSave.StatusCode);
                using(var normal=await ReadJoined())
                {
                    Assert.Equal(persistedPivot.Revision,normal.RootElement.GetProperty("pivotRevision").GetString());
                    Assert.Equal(idColumn.Guid,normal.RootElement.GetProperty("savedPivot").GetProperty("rowOutputGuids")[0].GetGuid());
                    Assert.Equal(2,normal.RootElement.GetProperty("data").GetArrayLength());
                }
                var savedPivotRevision=persistedPivot.Revision;
                using(var storedPreview=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,savedPivotRevision}))
                {
                    storedPreview.EnsureSuccessStatusCode();
                    var actual=(await storedPreview.Content.ReadFromJsonAsync<ReportPreviewDto>())!;
                    Assert.Equal(new[]{"2","10"},actual.Pivot!.GrandTotals);
                    Assert.Equal(savedPivotRevision,actual.PivotRevision);
                }
                // Save a chart against the saved Pivot calculation, not a physical or output-field ID.
                var chartDesign=await http.GetFromJsonAsync<ChartDesignDto>($"{root}/ChartDesign/{joinedReport.GUID}");
                Assert.NotNull(chartDesign!.SavedPivot);
                var pivotChart=new ChartDefinition(Guid.NewGuid(),"آمار گروهی","bar",null,new(),true,false)
                    {PivotMeasureGuid=pivotRequest.Measures[0].MeasureGuid};
                using(var saveChart=await http.PutAsJsonAsync($"{root}/ChartDesign",new SaveChartDesignCommand(joinedReport.GUID,chartDesign.Revision,new(){pivotChart})))
                    saveChart.EnsureSuccessStatusCode();
                using(var chartPreview=await http.PostAsJsonAsync($"{root}/ChartPreview/{joinedReport.GUID}",pivotChart))
                {
                    chartPreview.EnsureSuccessStatusCode();
                    var projected=(await chartPreview.Content.ReadFromJsonAsync<ChartData>())!;
                    Assert.Null(projected.Error);Assert.Equal(new[]{"11","12"},projected.Labels);
                    Assert.Equal(new double?[]{1,0},projected.Series.Single(s=>s.Label=="دارای نتیجه").Values);
                    Assert.Equal(new double?[]{0,1},projected.Series.Single(s=>s.Label=="بدون نتیجه").Values);
                }
                using(var pivotChartResponse=await http.PostAsJsonAsync($"{root}/Charts/{joinedReport.GUID}",new{chartGuid=pivotChart.Guid,filters=Array.Empty<RuntimeValue>()}))
                {
                    pivotChartResponse.EnsureSuccessStatusCode();
                    var projected=Assert.Single((await pivotChartResponse.Content.ReadFromJsonAsync<List<ChartData>>())!);
                    Assert.Null(projected.Error);Assert.Equal(new[]{"11","12"},projected.Labels);
                }
                using(var outputPreview=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,useSavedPivot=true}))
                {
                    outputPreview.EnsureSuccessStatusCode();
                    var actual=(await outputPreview.Content.ReadFromJsonAsync<ReportPreviewDto>())!;
                    Assert.True(actual.PivotConfigured);Assert.Empty(actual.Data);
                    Assert.Equal(0,actual.TotalPages);Assert.Equal(savedPivotRevision,actual.PivotRevision);
                    Assert.Equal(new[]{"2","10"},actual.Pivot!.GrandTotals);
                    var projected=Assert.Single(actual.PivotCharts!);
                    Assert.Equal(pivotChart.Guid,projected.Definition.Guid);Assert.Null(projected.Error);
                    Assert.Equal(new double?[]{1,0},projected.Series.Single(s=>s.Label=="دارای نتیجه").Values);
                }
                using(var ambiguous=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,useSavedPivot=true,savedPivotRevision}))
                    Assert.Equal(HttpStatusCode.BadRequest,ambiguous.StatusCode);
                using(var mixed=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,pivot=pivotRequest,savedPivotRevision}))
                    Assert.Equal(HttpStatusCode.BadRequest,mixed.StatusCode);
                using(var storedCsv=await http.PostAsJsonAsync($"{root}/Export/{joinedReport.GUID}/csv",new{savedPivotRevision}))
                {
                    storedCsv.EnsureSuccessStatusCode();
                    var csvPivotText=await storedCsv.Content.ReadAsStringAsync();
                    Assert.Contains("جمع کل",csvPivotText);
                    Assert.Contains("شناسه",csvPivotText);Assert.DoesNotContain("نوع سطر",csvPivotText);Assert.DoesNotContain("کلید سطر",csvPivotText);Assert.DoesNotContain("[",csvPivotText);
                    Assert.Contains("10",csvPivotText);
                }
                using(var storedExcel=await http.PostAsJsonAsync($"{root}/Export/{joinedReport.GUID}/xlsx",new{savedPivotRevision}))
                {
                    storedExcel.EnsureSuccessStatusCode();
                    using var matrixZip=new ZipArchive(await storedExcel.Content.ReadAsStreamAsync());
                    var sheet=matrixZip.GetEntry("xl/worksheets/sheet1.xml");Assert.NotNull(sheet);
                    using var reader=new StreamReader(sheet!.Open());var xml=await reader.ReadToEndAsync();
                    Assert.Contains("شناسه",xml);Assert.Contains("showGridLines",xml);
                    var workbookSheet=XDocument.Parse(xml);XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                    Assert.Equal("عنوان اکسل",workbookSheet.Descendants(ns+"c").First().Value);
                    Assert.Equal("3",(string?)workbookSheet.Descendants(ns+"pane").Single().Attribute("ySplit"));
                    Assert.Equal("1",(string?)workbookSheet.Descendants(ns+"pane").Single().Attribute("xSplit"));
                    Assert.Contains(workbookSheet.Descendants(ns+"mergeCell"),m=>(string?)m.Attribute("ref")=="A2:A3");
                    Assert.Contains(workbookSheet.Descendants(ns+"v"),v=>v.Value=="10");
                    using var stylePart=matrixZip.GetEntry("xl/styles.xml")!.Open();
                    var styled=XDocument.Load(stylePart);
                    Assert.Contains(styled.Descendants(ns+"fgColor"),c=>(string?)c.Attribute("rgb")=="FF112233");
                    Assert.DoesNotContain("نوع سطر",xml);Assert.DoesNotContain("کلید سطر",xml);
                }
                using(var storedPdf=await http.PostAsJsonAsync($"{root}/ExportPdfData/{joinedReport.GUID}",new{savedPivotRevision}))
                {
                    storedPdf.EnsureSuccessStatusCode();
                    var matrixPdf=(await storedPdf.Content.ReadFromJsonAsync<ExportPdfData>())!;
                    Assert.Equal(3,matrixPdf.Rows.Count);
                    AssertPrintTemplate(matrixPdf.PrintTemplate);
                    Assert.Equal(fontRegistry.Asset.Font.RegularBase64,matrixPdf.PrintFont!.Font.RegularBase64);
                    var projected=Assert.Single(matrixPdf.Charts!);
                    Assert.Equal(pivotChart.Guid,projected.Definition.Guid);Assert.Null(projected.Error);
                    Assert.Equal(new[]{"11","12"},projected.Labels);
                    Assert.Equal(new double?[]{1,0},projected.Series.Single(s=>s.Label=="دارای نتیجه").Values);
                    Assert.Equal(1,matrixPdf.PivotRowHeaders);Assert.Equal<long?>(2L,matrixPdf.PivotSourceRows);
                    Assert.Equal("شناسه",matrixPdf.Headers[0]);Assert.Equal("جمع کل",matrixPdf.Rows.Last()[0]);
                    Assert.DoesNotContain(matrixPdf.Headers,h=>h.Contains("کلید سطر")||h.Contains("["));
                    Assert.All(matrixPdf.Rows,r=>Assert.DoesNotContain("[",r[0]));
                    Assert.Contains("10",matrixPdf.Rows.Last());
                }
                using(var withoutCharts=await http.PostAsJsonAsync($"{root}/ExportPdfData/{joinedReport.GUID}",new{savedPivotRevision,includeCharts=false,includePrintFont=false}))
                {
                    withoutCharts.EnsureSuccessStatusCode();
                    var without=(await withoutCharts.Content.ReadFromJsonAsync<ExportPdfData>())!;
                    Assert.Null(without.Charts);Assert.Null(without.PrintFont);
                }
                using(var forgedSave=await http.PutAsJsonAsync(settingsUrl,savePivotCommand with{
                    Revision=savedPivotRevision,PivotUpdate=new LegacyPivotUpdate(false,pivotRequest with{RowOutputGuids=new[]{joinedKey.GUID}})}))
                    Assert.Equal(HttpStatusCode.BadRequest,forgedSave.StatusCode);
                using(var layoutChanged=await http.PutAsJsonAsync(settingsUrl,new SaveDesignerSettingsCommand(joinedReport.GUID,
                    savedPivotRevision,new(){[join.GUID]=new(360,20,400,300)},null,null)))
                    layoutChanged.EnsureSuccessStatusCode();
                using(var staleExport=await http.PostAsJsonAsync($"{root}/Export/{joinedReport.GUID}/csv",new{savedPivotRevision}))
                    Assert.Equal(HttpStatusCode.BadRequest,staleExport.StatusCode);
                using(var normal=await ReadJoined())
                {
                    Assert.True(normal.RootElement.TryGetProperty("savedPivot",out _));
                    savedPivotRevision=normal.RootElement.GetProperty("pivotRevision").GetString()!;
                }
                var countColumn=new OutputColumnDefinition(Guid.NewGuid(),joinedRank.GUID,"formula","تعداد نتایج معتبر",null,
                    Formula:new ReportFormula("countWhere",null,new(){new(joinedRank.GUID,"gt",new(){"5"},new(){new("toInteger",new())})}));
                using var countSaved=await http.PutAsJsonAsync(designerUrl,new SaveDesignerOutputCommand(joinedReport.GUID,savedOutput.Revision,new(){countColumn}));
                countSaved.EnsureSuccessStatusCode();
                using(var joined=await ReadJoined())
                {
                    Assert.Equal(1m,Assert.Single(joined.RootElement.GetProperty("data").EnumerateArray()).GetProperty(OutputColumnDocument.Alias(countColumn.Guid)).GetDecimal());
                    Assert.False(joined.RootElement.TryGetProperty("savedPivot",out _));
                    savedPivotRevision=joined.RootElement.GetProperty("pivotRevision").GetString()!;
                }
                using(var staleDefinition=await http.PostAsJsonAsync($"{root}/Export/{joinedReport.GUID}/csv",new{savedPivotRevision}))
                    Assert.Equal(HttpStatusCode.BadRequest,staleDefinition.StatusCode);
                using(var removed=await http.PutAsJsonAsync(settingsUrl,new SaveDesignerSettingsCommand(joinedReport.GUID,
                    savedPivotRevision,null,null,null,new LegacyPivotUpdate(true))))
                    removed.EnsureSuccessStatusCode();
                using(var ordinaryPreview=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=25,useSavedPivot=true}))
                {
                    ordinaryPreview.EnsureSuccessStatusCode();
                    var actual=(await ordinaryPreview.Content.ReadFromJsonAsync<ReportPreviewDto>())!;
                    Assert.False(actual.PivotConfigured);Assert.Null(actual.Pivot);Assert.Single(actual.Data);
                }
                using var originalAgain=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters});
                originalAgain.EnsureSuccessStatusCode();
                using(var originalBody=JsonDocument.Parse(await originalAgain.Content.ReadAsStringAsync()))
                    Assert.Equal(11,Assert.Single(originalBody.RootElement.GetProperty("data").EnumerateArray()).GetProperty(alias).GetInt32());

                var forged=new[]{new RuntimeValue(filterId,new(){"99"})};
                using var invalid=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters=forged});
                Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
                var authorizedSettings=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}");
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","107");
                var restricted=await http.GetFromJsonAsync<List<DesignerItem>>($"{root}/Designer/Sources/{catalog.GUID}");
                Assert.Empty(restricted!);
                using var deniedDescriptor=await http.GetAsync($"{descriptorUrl}/{source.GUID}");
                Assert.Equal(HttpStatusCode.BadRequest,deniedDescriptor.StatusCode);
                Assert.Equal(await unknownSource.Content.ReadAsStringAsync(),await deniedDescriptor.Content.ReadAsStringAsync());
                using var denied=await http.PostAsJsonAsync($"{root}/Preview/{report.GUID}",new{pageNumber=1,pageSize=25,filters});
                Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using var deniedLookup=await http.GetAsync($"{root}/Filters/{report.GUID}/{lookupId}/Options");
                Assert.Equal(HttpStatusCode.BadRequest,deniedLookup.StatusCode);
                using var deniedFont=await http.GetAsync($"{settingsUrl}/{joinedReport.GUID}?fontFamilyId={fontReference.FamilyId}&fontVersionId={fontReference.VersionId}");
                Assert.Equal(HttpStatusCode.BadRequest,deniedFont.StatusCode);
                using(var deniedExcel=await http.PostAsJsonAsync($"{root}/Export/{report.GUID}/xlsx",new{filters}))
                    Assert.Equal(HttpStatusCode.BadRequest,deniedExcel.StatusCode);
                using(var deniedPdf=await http.PostAsJsonAsync($"{root}/ExportPdfData/{report.GUID}",new{filters}))
                    Assert.Equal(HttpStatusCode.BadRequest,deniedPdf.StatusCode);
                using(var deniedTemplate=await http.PutAsJsonAsync(settingsUrl,printSave with{Revision=authorizedSettings!.Revision}))
                    Assert.Equal(HttpStatusCode.BadRequest,deniedTemplate.StatusCode);
                if(live)
                {
                    // Reuse the already verified joined report for the browser's saved-Pivot
                    // acceptance route. The preceding regression intentionally replaced its output
                    // and removed its Pivot, so restore both through real HTTP. Clear the fake
                    // font template: the browser must exercise actual default-font PDF rendering.
                    http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");
                    var browserOutput=await http.GetFromJsonAsync<DesignerOutput>($"{designerUrl}/{joinedReport.GUID}");
                    using(var restoredOutput=await http.PutAsJsonAsync(designerUrl,new SaveDesignerOutputCommand(joinedReport.GUID,
                        browserOutput!.Revision,new(){idColumn,rankColumn,caseColumn})))
                        restoredOutput.EnsureSuccessStatusCode();
                    var browserSettings=await http.GetFromJsonAsync<DesignerSettingsDto>($"{settingsUrl}/{joinedReport.GUID}");
                    using var clearedTemplate=await http.PutAsJsonAsync(settingsUrl,new SaveDesignerSettingsCommand(joinedReport.GUID,
                        browserSettings!.Revision,null,null,null,PrintTemplateUpdate:new(true,null)));
                    clearedTemplate.EnsureSuccessStatusCode();
                    var clearedSettings=(await clearedTemplate.Content.ReadFromJsonAsync<DesignerSettingsDto>())!;
                    Assert.Null(clearedSettings.Settings.PrintTemplate);
                    using var restoredPivot=await http.PutAsJsonAsync(settingsUrl,savePivotCommand with{Revision=clearedSettings.Revision});
                    restoredPivot.EnsureSuccessStatusCode();
                    using(var livePivot=await http.PostAsJsonAsync($"{root}/Preview/{joinedReport.GUID}",new{pageNumber=1,pageSize=1,useSavedPivot=true}))
                    {
                        livePivot.EnsureSuccessStatusCode();
                        var actual=(await livePivot.Content.ReadFromJsonAsync<ReportPreviewDto>())!;
                        Assert.NotNull(actual.SavedPivot);
                        Assert.Equal(2,actual.Pivot!.SourceRows);
                        Assert.Equal(new[]{"2","10"},actual.Pivot.GrandTotals);
                    }
                    var json=JsonSerializer.Serialize(new{baseUrl=app.Urls.Single(),reportId=report.GUID,pivotReportId=joinedReport.GUID,filterId,lookupId,chartId});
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

