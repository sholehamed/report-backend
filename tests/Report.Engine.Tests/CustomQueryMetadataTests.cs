using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Data;
using Application.Common.Interfaces;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Application.Repository;
using Dapper;
using Domain.Entities;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Xunit;

namespace Report.Engine.Tests;

public class CustomQueryMetadataTests
{
    private sealed class IndependentDraftTestClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; }=new(2026,1,1,0,0,0,TimeSpan.Zero);
        public override DateTimeOffset GetUtcNow()=>Now;
    }

    private sealed class AdmissionCaller(IndependentExportOwner owner):IIndependentExportAuthenticatedCaller
    {
        public IndependentExportOwner? Owner=owner;
        public Task<IndependentExportOwner?> Resolve(CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(Owner);
        }
    }

    // Structural font fixture; actual font decoding and PDF embedding have dedicated live CI.
    private sealed class PrintFontFixtureRegistry : IIndependentPrintFontRegistry
    {
        private readonly PrintFontAsset asset;
        public PrintFontFixtureRegistry()
        {
            var bytes=new byte[48];System.Text.Encoding.ASCII.GetBytes("wOF2").CopyTo(bytes,0);
            asset=IndependentPrintFontRegistryContract.CreateBuiltIn("vazirmatn","وزیرمتن",new(bytes,bytes));
        }
        public IReadOnlyList<PrintFontDescriptor> List()=>new[]{asset.Descriptor};
        public PrintFontAsset Default()=>asset;
        public PrintFontAsset Resolve(PrintFontReference reference)
        {
            IndependentPrintFontRegistryContract.RequireMatch(reference,asset);
            return asset;
        }
    }

    private sealed class PrintPreviewFixtureRenderer : IIndependentReportPdfRenderer
    {
        public IndependentPdfDocument? Document {get;private set;}
        public Task<byte[]> RenderAsync(IndependentPdfDocument document,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();Document=document;
            return Task.FromResult(System.Text.Encoding.ASCII.GetBytes("%PDF-fixture"));
        }
        public Task<byte[]> RenderWithFontAsync(IndependentPdfDocument document,IndependentPrintFont font,CancellationToken ct=default)
            =>RenderAsync(document,ct);
    }

    [Fact]
    public async Task VerifiesSavedRevisionWithRestrictedLoginAndLiveMetadata()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }

        var readyFile=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_READY_FILE");
        var doneFile=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_DONE_FILE");
        var live=!string.IsNullOrWhiteSpace(readyFile)||!string.IsNullOrWhiteSpace(doneFile);
        var extended=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_EXTENDED")=="true";
        Assert.True(!extended||live,"Extended browser fixtures require the isolated ready/done handshake.");
        var layoutBrowser=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_LAYOUTS")=="true";
        Assert.True(!layoutBrowser||(extended&&live),"Layout browser fixtures require the isolated extended ready/done handshake.");
        var pivotBrowser=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_PIVOT")=="true";
        Assert.True(!pivotBrowser||layoutBrowser,"Pivot browser fixtures require the isolated layout handshake.");
        var printBrowser=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_PRINT")=="true";
        Assert.True(!printBrowser||layoutBrowser,"Print browser fixtures require the isolated layout handshake.");
        var exportBrowser=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_EXPORTS")=="true";
        Assert.True(!exportBrowser||printBrowser,"Export browser fixtures require the isolated native print handshake.");
        var exportLoad=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_EXPORT_LOAD")=="true";
        Assert.True(!exportLoad||exportBrowser,"Real export load requires the disposable authenticated export handshake.");
        var exportConcurrent=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_EXPORT_CONCURRENT")=="true";
        Assert.True(!exportConcurrent||exportLoad,"Concurrent load requires the larger disposable export fixture.");
        var manualDesigner=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_MANUAL")== "true";
        if(manualDesigner)
        {
            Assert.True(live&&extended&&layoutBrowser&&pivotBrowser&&!exportLoad&&Environment.GetEnvironmentVariable("CI")!="true",
                "Manual designer requires the local disposable extended fixture, never CI or a load test.");
            var server=new SqlConnectionStringBuilder(cs).DataSource;
            Assert.Matches(@"(?i)^(?:tcp:)?(?:localhost|127\.0\.0\.1|\.|\(local\))(?:\\[A-Za-z0-9_]+|,\d+)?$",server);
        }
        var pivotExportBrowser=Environment.GetEnvironmentVariable("REPORT_BINDING_BROWSER_PIVOT_EXPORT")== "true";
        Assert.True(!pivotExportBrowser||(pivotBrowser&&printBrowser&&exportBrowser&&!exportLoad),
            "Pivot download browser acceptance requires the small isolated authenticated pivot/print/export handshake.");
        var printBundle=Environment.GetEnvironmentVariable("REPORT_PDF_BUNDLE_ROOT");
        if(printBrowser)
            Assert.True(!string.IsNullOrWhiteSpace(printBundle)&&Path.IsPathFullyQualified(printBundle)&&Directory.Exists(printBundle),
                "Print browser fixtures require a provisioned absolute PDF bundle root.");
        async Task HoldBrowser(object payload)
        {
            var json=JsonSerializer.Serialize(payload,new JsonSerializerOptions(JsonSerializerDefaults.Web));
            await File.WriteAllTextAsync(readyFile!+".tmp",json);
            File.Move(readyFile!+".tmp",readyFile!);
            using var timeout=new CancellationTokenSource(TimeSpan.FromMinutes(manualDesigner?60:8));
            while(!File.Exists(doneFile!))await Task.Delay(200,timeout.Token);
            Assert.Equal("success",(await File.ReadAllTextAsync(doneFile!)).Trim());
        }
        if(live)
        {
            Assert.False(string.IsNullOrWhiteSpace(readyFile));
            Assert.False(string.IsNullOrWhiteSpace(doneFile));
            Assert.NotEqual(Path.GetFullPath(readyFile!),Path.GetFullPath(doneFile!));
            Assert.False(File.Exists(readyFile)||File.Exists(doneFile)||File.Exists(readyFile+".tmp"));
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
        using var browserExports=exportBrowser?new IndependentExportBrowserFixture(role,org,exportConcurrent):null;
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
            var legacyReport=new Domain.Entities.Report{Name="گزارش قبلی",TargetTableGUID=table.GUID};
            db.Report.Add(legacyReport);
            await db.SaveChangesAsync();
            await masterConnection.ExecuteAsync("CREATE LOGIN "+principal+" WITH PASSWORD = '"+password+"', CHECK_POLICY=OFF, CHECK_EXPIRATION=OFF");
            loginCreated=true;
            await using var source=new SqlConnection(admin.ConnectionString);
            await source.OpenAsync();
            await source.ExecuteAsync("DROP TABLE dbo.IndependentReportLayout; DROP TABLE dbo.IndependentReportDataset; DROP TABLE dbo.IndependentReportDesign; DROP TABLE dbo.ReportParameterProfile; DROP TABLE dbo.QueryReportDesign;");
            var upgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-32A-query-report-design.sql"));
            await source.ExecuteAsync(upgrade);await source.ExecuteAsync(upgrade);
            var parameterUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-33B1-parameter-profile.sql"));
            await source.ExecuteAsync(parameterUpgrade);await source.ExecuteAsync(parameterUpgrade);
            var independentUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-35C3-independent-report.sql"));
            await source.ExecuteAsync(independentUpgrade);await source.ExecuteAsync(independentUpgrade);
                var layoutUpgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36D1-independent-layout.sql"));
                await source.ExecuteAsync(layoutUpgrade);await source.ExecuteAsync(layoutUpgrade);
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
            // A SQL-authenticated administrator is supported; preview authorization is still separate.
            if(admin.IntegratedSecurity)
                await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            else
            {
                var adminVerified=await service.Verify(first.QueryGuid,first.RevisionGuid,values);
                Assert.True(adminVerified.MetadataVerified);
                Assert.False(adminVerified.ExecutionAllowed);
                Assert.Equal(3,adminVerified.Columns.Count);
            }
            config[key]=reader.ConnectionString;

            var designs=new QueryReportDesignService(db,service,config);
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Create("طرح",first.QueryGuid,first.RevisionGuid,new[]{3,1},values));
            config["Report:EnableQueryReportDesigns"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Create("طرح",first.QueryGuid,first.RevisionGuid,new[]{2,2},values));
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Create("طرح",first.QueryGuid,Guid.NewGuid(),new[]{1},values));
            var design=await designs.Create("طرح گزارش کوئری",first.QueryGuid,first.RevisionGuid,new[]{3,2},values);
            Assert.Equal(first.RevisionGuid,design.RevisionGuid);
            Assert.Equal("query",design.SourceKind);Assert.False(design.RuntimeAvailable);
            Assert.Equal(new[]{3,2},design.SelectedOrdinals);
            Assert.Equal("امتیاز",design.Columns[1].Label);
            var third=await store.Save(first.QueryGuid,second.RevisionGuid,draft with{
                OutputLabels=new[]{new CustomQueryOutputLabel(2,"Score","عنوان جدیدتر")}});
            Assert.NotEqual(third.RevisionGuid,design.RevisionGuid);
            await using(var fresh=new ApplicationDbContext(options,new AuthService(accessor)))
            {
                var freshPolicy=new ReportFieldPolicy(fresh,external);
                var freshStore=new CustomQueryDraftStore(fresh,freshPolicy,external,config);
                var freshMetadata=new CustomQueryMetadataService(fresh,freshStore,freshPolicy,external,config,new CustomQueryMetadataVerifier(config));
                var loaded=await new QueryReportDesignService(fresh,freshMetadata,config).Read(design.Guid,values);
                Assert.Equal(first.RevisionGuid,loaded.RevisionGuid);
                Assert.Equal("امتیاز",loaded.Columns[1].Label);
                Assert.Equal(new[]{3,2},loaded.SelectedOrdinals);
                Assert.Equal(table.GUID,(await fresh.Report.AsNoTracking().SingleAsync(r=>r.GUID==legacyReport.GUID)).TargetTableGUID);
            }
            await source.ExecuteAsync("ALTER TABLE dbo.LabRows ALTER COLUMN Id bigint NOT NULL");
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Read(design.Guid,values));
            await source.ExecuteAsync("ALTER TABLE dbo.LabRows ALTER COLUMN Id int NOT NULL");
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Read(design.Guid,values));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            Assert.Single(await db.QueryReportDesign.AsNoTracking().ToListAsync());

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
            Assert.True((await service.Verify(first.QueryGuid,first.RevisionGuid,values)).MetadataVerified);
            await source.ExecuteAsync("REVOKE UPDATE ON OBJECT::dbo.LabRows FROM "+principal);
            await source.ExecuteAsync("GRANT UPDATE ON OBJECT::dbo.LabRows (Score) TO "+principal);
            Assert.True((await service.Verify(first.QueryGuid,first.RevisionGuid,values)).MetadataVerified);
            await source.ExecuteAsync("REVOKE UPDATE ON OBJECT::dbo.LabRows (Score) FROM "+principal);
            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabRows FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabRows TO "+principal);
            // Revoking an application grant must also invalidate the metadata path.
            grants[1].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Verify(first.QueryGuid,first.RevisionGuid,values));
            Assert.Equal(12.34m,await source.QuerySingleAsync<decimal>("SELECT Score FROM dbo.LabRows"));

            // Preview is separately gated, and all results use the same verified connection path.
            grants[1].IsDelete=false;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Preview(first.QueryGuid,first.RevisionGuid,values));
            config["Report:EnableCustomQueryPreview"]="true";
            var initial=await service.Preview(first.QueryGuid,first.RevisionGuid,values);
            Assert.True(initial.MetadataVerified);Assert.False(initial.HasMore);
            Assert.Equal(new string?[]{"1","12.34","1"},Assert.Single(initial.Rows));
            var designedPreview=await designs.Preview(design.Guid,values);
            Assert.Equal(new string?[]{"1","12.34"},Assert.Single(designedPreview.Rows));
            Assert.Equal(first.RevisionGuid,designedPreview.Design.RevisionGuid);
            Assert.Equal(new[]{3,2},designedPreview.Design.SelectedOrdinals);
            config["Report:EnableQueryReportDesigns"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Preview(design.Guid,values));
            config["Report:EnableQueryReportDesigns"]="true";
            grants[1].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Read(design.Guid,values));
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.Preview(design.Guid,values));
            grants[1].IsDelete=false;await db.SaveChangesAsync();
            await source.ExecuteAsync("""
                INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted) VALUES
                   (2,NULL,99,@org,0),(1001,99,99,@other,0),(1002,99,99,@org,1);
                DECLARE @i int=3;
                WHILE @i<=105
                BEGIN
                   INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted) VALUES(@i,12.34,99,@org,0);
                   SET @i=@i+1;
                END;
                """,new{org,other=Guid.NewGuid()});
            var count=await store.Create(new(1,catalog.GUID,"تعداد","SELECT COUNT(Score) AS Total FROM dbo.LabRows",
                Array.Empty<CustomQueryParameter>()));
            var countResult=await service.Preview(count.QueryGuid,count.RevisionGuid,new Dictionary<string,string?>());
            Assert.Equal("104",Assert.Single(Assert.Single(countResult.Rows)));
            var all=await store.Create(new(1,catalog.GUID,"ردیف‌ها","SELECT Id, Score FROM dbo.LabRows",
                Array.Empty<CustomQueryParameter>()));
            var capped=await service.Preview(all.QueryGuid,all.RevisionGuid,new Dictionary<string,string?>());
            Assert.Equal(100,capped.Rows.Count);Assert.True(capped.HasMore);Assert.Equal(100,capped.PreviewLimit);
            Assert.All(capped.Rows,row=>Assert.InRange(int.Parse(row[0]!),1,105));
            // RPT-36B.2: an authorized complete read is not the 100-row preview.
            var totalsValues=new Dictionary<string,string?>();
            var totalsDesign=await designs.Create("طرح محاسبات کامل",all.QueryGuid,all.RevisionGuid,new[]{2,1},totalsValues);
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.ReadComplete(totalsDesign.Guid,totalsValues));
            config["Report:EnableTableFooterDatasetTotals"]="true";
            try
            {
                var completeRows=await designs.ReadComplete(totalsDesign.Guid,totalsValues);
                Assert.Equal(totalsDesign.Guid,completeRows.Design.Guid);
                Assert.Equal(new[]{2,1},completeRows.Design.SelectedOrdinals);
                Assert.Equal(105,completeRows.Rows.Count);
                Assert.All(completeRows.Rows,row=>Assert.InRange(int.Parse(row[1]!),1,105));
                Assert.Equal(105,completeRows.Rows.Select(row=>row[1]).Distinct().Count());
                Assert.Null(Assert.Single(completeRows.Rows.Where(row=>row[1]=="2"))[0]);
                var footerSchema=new IndependentDatasetSchema(Guid.NewGuid(),completeRows.Design.SelectedOrdinals
                    .Select((n,i)=>completeRows.Design.Columns[n-1] with{Ordinal=i+1}).ToArray());
                var footerCols=footerSchema.Columns.Select(col=>new TableLayoutColumn(Guid.NewGuid(),
                    TableLayoutField.From(col),120,"end")).ToArray();
                var footerTable=new ReportTableLayout(1,Guid.NewGuid(),footerSchema.DatasetGuid,footerCols,
                    footerCols.Select(col=>new TableHeaderNode(Guid.NewGuid(),"عنوان",col.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
                var footer=new ReportTableFooter(1,footerTable.TableGuid,footerTable.DatasetGuid,"dataset",null,new[]{
                    new TableFooterRow(new[]{
                        new TableFooterCell(Guid.NewGuid(),footerCols[0].ColumnGuid,1,"aggregate",Operation:"sum",ValueColumnGuid:footerCols[0].ColumnGuid),
                        new TableFooterCell(Guid.NewGuid(),footerCols[1].ColumnGuid,1,"aggregate",Operation:"countRows")
                    })
                });
                var evaluated=ReportTableFooterContract.Evaluate(footerTable,footerSchema,footer,
                    new TableFooterSnapshot(footerSchema.DatasetGuid,"dataset",null,true,completeRows.Rows));
                Assert.Equal(new[]{"1283.36","105"},evaluated.Cells.Select(cell=>cell.Value));
                grants[1].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>designs.ReadComplete(totalsDesign.Guid,totalsValues));}
                finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                using(var canceled=new CancellationTokenSource())
                {
                    canceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>designs.ReadComplete(totalsDesign.Guid,totalsValues,canceled.Token));
                }
                // Add a bounded synthetic overflow population, then restore the original fixture.
                try
                {
                    await source.ExecuteAsync("""
                        WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n))
                        INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted)
                        SELECT 20000+a.n*1000+b.n*100+c.n*10+d.n,12.34,99,@org,0
                        FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d;
                        """,new{org});
                    await Assert.ThrowsAsync<ServiceExeption>(()=>designs.ReadComplete(totalsDesign.Guid,totalsValues));
                    // RPT-36E.7a: only a private streaming consumer may read beyond
                    // the buffered complete-read guard; the legacy paths stay unchanged.
                    long streamed=0,nulls=0;
                    decimal sum=0;
                    ValueTask Collect(IReadOnlyList<string?> row,CancellationToken token)
                    {
                        token.ThrowIfCancellationRequested();
                        Assert.Equal(2,row.Count);
                        var id=int.Parse(row[1]!,System.Globalization.CultureInfo.InvariantCulture);
                        Assert.True(id is >=1 and <=105 or >=20000 and <30000);
                        if(row[0]==null)nulls++;
                        else sum+=decimal.Parse(row[0]!,System.Globalization.CultureInfo.InvariantCulture);
                        streamed++;
                        return ValueTask.CompletedTask;
                    }
                    await Assert.ThrowsAsync<ServiceExeption>(()=>designs.StreamRows(totalsDesign.Guid,totalsValues,Collect));
                    Assert.Equal(0,streamed);
                    config["Report:EnableIndependentStreaming"]="true";
                    try
                    {
                        Assert.Equal(10105L,await designs.StreamRows(totalsDesign.Guid,totalsValues,Collect));
                        Assert.Equal(10105L,streamed);
                        Assert.Equal(1L,nulls);
                        Assert.Equal(124683.36m,sum);
                        // Exercise the real scoped reader-to-private-spool path.
                        // The producer count becomes valid only after all post-read checks.
                        var spoolRoot=Directory.CreateTempSubdirectory("report-live-spool-").FullName;
                        config["ReportExport:Jobs:Spool:Root"]=spoolRoot;
                        config["ReportExport:Jobs:Spool:Enabled"]="true";
                        try
                        {
                            var spoolStorage=new IndependentExportRowSpoolStorage(config);
                            await using(var spool=await spoolStorage.Capture(2,
                                (sink,token)=>designs.StreamRows(totalsDesign.Guid,totalsValues,sink,token)))
                            {
                                Assert.Equal(10105L,spool.Rows);
                                long replayNulls=0;
                                decimal replaySum=0;
                                Assert.Equal(10105L,await spool.Replay((row,token)=>{
                                    if(row[0]==null)replayNulls++;
                                    else replaySum+=decimal.Parse(row[0]!,System.Globalization.CultureInfo.InvariantCulture);
                                    return ValueTask.CompletedTask;
                                }));
                                Assert.Equal(1L,replayNulls);
                                Assert.Equal(124683.36m,replaySum);
                            }
                            Assert.Empty(Directory.GetFileSystemEntries(spoolRoot));
                        }
                        finally
                        {
                            config["ReportExport:Jobs:Spool:Enabled"]="false";
                            config["ReportExport:Jobs:Spool:Root"]=null;
                            Directory.Delete(spoolRoot,true);
                        }
                        using(var cancelStream=new CancellationTokenSource())
                        {
                            int delivered=0;
                            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>designs.StreamRows(totalsDesign.Guid,totalsValues,
                                (row,token)=>{
                                    if(++delivered==3)cancelStream.Cancel();
                                    return ValueTask.CompletedTask;
                                },cancelStream.Token));
                            Assert.Equal(3,delivered);
                        }
                        int deniedRows=0;
                        grants[1].IsDelete=true;await db.SaveChangesAsync();
                        try
                        {
                            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.StreamRows(totalsDesign.Guid,totalsValues,
                                (row,token)=>{deniedRows++;return ValueTask.CompletedTask;}));
                            Assert.Equal(0,deniedRows);
                        }
                        finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                        // Disable during the sink callback; no successful count
                        // may escape even though provisional rows were consumed.
                        int partial=0;
                        await Assert.ThrowsAsync<ServiceExeption>(()=>designs.StreamRows(totalsDesign.Guid,totalsValues,
                            (row,token)=>{
                                if(++partial==2)config["Report:EnableIndependentStreaming"]="false";
                                return ValueTask.CompletedTask;
                            }));
                        Assert.Equal(2,partial);
                    }
                    finally{config["Report:EnableIndependentStreaming"]="false";}
                    var stillCapped=await designs.Preview(totalsDesign.Guid,totalsValues);
                    Assert.Equal(100,stillCapped.Rows.Count);Assert.True(stillCapped.HasMore);
                }
                finally{await source.ExecuteAsync("DELETE FROM dbo.LabRows WHERE Id>=20000 AND Id<30000");}
            }
            finally{config["Report:EnableTableFooterDatasetTotals"]="false";}
            await Assert.ThrowsAsync<ServiceExeption>(()=>designs.ReadComplete(totalsDesign.Guid,totalsValues));
            var nullable=await store.Create(new(1,catalog.GUID,"مقدار خالی","SELECT Score FROM dbo.LabRows WHERE Id = @id",
                new[]{new CustomQueryParameter("@id","شناسه","integer",true,"user")}));
            var nullResult=await service.Preview(nullable.QueryGuid,nullable.RevisionGuid,new Dictionary<string,string?>{{"@id","2"}});
            Assert.Null(Assert.Single(Assert.Single(nullResult.Rows)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Preview(first.QueryGuid,Guid.Empty,values));
            await Assert.ThrowsAsync<ServiceExeption>(()=>service.Preview(first.QueryGuid,first.RevisionGuid,new Dictionary<string,string?>{{"@min","0.1"},{"@extra","2"}}));

            // A second registered table is independently authorized on the same restricted session.
            var projects=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="پروژه‌ها",EnName="LabProjects",Schema="dbo",KeyName="Id",CreatedByIP="",LastModifiedByIP=""};
            var projectId=new Field{TableGUID=projects.GUID,EnName="Id",Name="شناسه پروژه",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
            var projectTitle=new Field{TableGUID=projects.GUID,EnName="Title",Name="عنوان پروژه",FieldType="text",CreatedByIP="",LastModifiedByIP=""};
            var projectGrants=new[]{projectId,projectTitle}.Select(f=>new Permission{FieldGuid=f.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
            db.AddRange(projects,projectId,projectTitle);db.AddRange(projectGrants);await db.SaveChangesAsync();
            await source.ExecuteAsync("""
                CREATE TABLE dbo.LabProjects(Id int NOT NULL, Title nvarchar(50) NOT NULL, OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL);
                INSERT dbo.LabProjects VALUES(1,N'One',@org,0),(2,N'Two',@org,0),(1001,N'Other',@other,0),(1002,N'Deleted',@org,1);
                """,new{org,other=Guid.NewGuid()});
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabProjects TO "+principal);
            var composition=new CustomQueryCompositionService(db,store,policy,external,config,new CustomQueryMetadataVerifier(config));
            var aId=Guid.NewGuid();var bId=Guid.NewGuid();
            var a=new CompositionSourceRef(aId,"table",projects.GUID,null,null,new[]{projectId.GUID,projectTitle.GUID},new Dictionary<string,string?>());
            var b=new CompositionSourceRef(bId,"query",null,first.QueryGuid,first.RevisionGuid,Array.Empty<Guid>(),values);
            var join=new CompositionPreviewRequest(a,b,"left",
                new[]{new DatasetJoinKey(new(aId,1),new(bId,1))},
                new[]{new DatasetColumnRef(aId,2),new DatasetColumnRef(bId,3),new DatasetColumnRef(bId,2)});
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join));
            config["Report:EnableComposedQueryPreview"]="true";
            var combined=await composition.Preview(join);
            Assert.True(combined.MetadataVerified);Assert.False(combined.HasMore);
            Assert.Equal(2,combined.Rows.Count);
            Assert.Equal(new[]{"عنوان پروژه","تعداد","امتیاز"},combined.Columns.Select(c=>c.Label));
            Assert.False(combined.Columns[0].Nullable);Assert.True(combined.Columns[1].Nullable);Assert.True(combined.Columns[2].Nullable);
            Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(combined.Rows.Where(r=>r[0]=="One")));
            Assert.Equal(new string?[]{"Two",null,null},Assert.Single(combined.Rows.Where(r=>r[0]=="Two")));
            var inner=await composition.Preview(join with{JoinKind="inner"});
            Assert.Equal("One",Assert.Single(inner.Rows)[0]);

            // Persist only the semantic definition and verified schema; values are supplied at runtime.
            var composedDesigns=new ComposedReportDesignService(db,composition,store,policy,external,config);
            static CompositionSourceDefinition DefinitionOf(CompositionSourceRef s)
                =>new(s.InstanceGuid,s.Kind,s.TableGuid,s.QueryGuid,s.RevisionGuid,s.FieldGuids);
            var definition=new CompositionDefinition(1,DefinitionOf(a),DefinitionOf(b),join.JoinKind,join.Keys,join.Projection);
            var runtime=new CompositionRuntimeValues(a.Values,b.Values);
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Create("طرح ترکیبی",definition,runtime));
            config["Report:EnableComposedReportDesigns"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Create("طرح نامعتبر",definition with{ContractVersion=2},runtime));
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Create("طرح نامعتبر",definition with{Projection=new[]{new DatasetColumnRef(aId,99)}},runtime));
            // RPT-51F: combine two authorized tables without authored SQL or runtime parameters.
            // Temporary left rows match inaccessible right rows; LEFT must return NULL, not leak them.
            await source.ExecuteAsync("INSERT dbo.LabProjects VALUES(1001,N'RightOther',@org,0),(1002,N'RightDeleted',@org,0)",new{org});
            var previousIndependentFlag=config["Report:EnableIndependentDatasetDesigns"];
            Guid? temporaryComposition=null,temporaryIndependent=null;
            try
            {
                var tableRight=new CompositionSourceRef(bId,"table",table.GUID,null,null,
                    new[]{fields[0].GUID,fields[1].GUID},new Dictionary<string,string?>());
                var tableJoin=join with{Right=tableRight,Projection=new[]{
                    new DatasetColumnRef(aId,2),new DatasetColumnRef(bId,1),new DatasetColumnRef(bId,2)}};
                var tablePreview=await composition.Preview(tableJoin);
                Assert.Equal(4,tablePreview.Rows.Count);
                Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(tablePreview.Rows.Where(r=>r[0]=="One")));
                Assert.Equal(new string?[]{"Two","2",null},Assert.Single(tablePreview.Rows.Where(r=>r[0]=="Two")));
                Assert.Equal(new string?[]{"RightOther",null,null},Assert.Single(tablePreview.Rows.Where(r=>r[0]=="RightOther")));
                Assert.Equal(new string?[]{"RightDeleted",null,null},Assert.Single(tablePreview.Rows.Where(r=>r[0]=="RightDeleted")));
                Assert.Equal(2,(await composition.Preview(tableJoin with{JoinKind="inner"})).Rows.Count);
                await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(tableJoin with{
                    Right=tableRight with{FieldGuids=new[]{Guid.NewGuid()}}}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(tableJoin with{
                    Right=tableRight with{Values=new Dictionary<string,string?>{{"@id","1"}}}}));
                var tableDefinition=new CompositionDefinition(1,DefinitionOf(a),DefinitionOf(tableRight),
                    tableJoin.JoinKind,tableJoin.Keys,tableJoin.Projection);
                var tableRuntime=new CompositionRuntimeValues(a.Values,tableRight.Values);
                var storedTableDesign=await composedDesigns.Create("دو جدول",tableDefinition,tableRuntime);temporaryComposition=storedTableDesign.Guid;
                var storedTableRow=await db.ComposedReportDesign.AsNoTracking().SingleAsync(d=>d.GUID==storedTableDesign.Guid);
                Assert.Equal(projects.GUID,storedTableRow.LeftTableGuid);Assert.Equal(table.GUID,storedTableRow.RightTableGuid);
                Assert.Null(storedTableRow.LeftRevisionGuid);Assert.Null(storedTableRow.RightRevisionGuid);
                Assert.Equal(4,(await composedDesigns.Preview(storedTableDesign.Guid,tableRuntime)).Rows.Count);
                config["Report:EnableIndependentDatasetDesigns"]="true";
                var tableResolver=new IndependentDatasetSourceResolver(db,store,service,composedDesigns,policy,external,config);
                var tableManifest=new IndependentDatasetManifest(1,new[]{new IndependentDatasetReference(
                    Guid.NewGuid(),"دو جدول","composition",storedTableDesign.Guid)});
                var tableCaptured=await tableResolver.Capture(tableManifest);
                Assert.Empty(tableCaptured.Identity.Routes);Assert.Empty(tableCaptured.TargetCatalog.Targets);
                var tableVerifier=new CustomQueryMetadataVerifier(config);
                var tableLookup=new ReportParameterTableLookup(db,policy,external,store,config,tableVerifier);
                var tableQueryLookup=new ReportParameterQueryLookup(service,config,tableVerifier);
                var tablePreflight=new IndependentDatasetPreflight(tableResolver,designs,composedDesigns,policy,external,config,tableLookup,tableQueryLookup);
                var tableStore=new IndependentReportDesignStore(db,tablePreflight,store,policy,external,config);
                var tableParameters=new ReportParameterDocument(1,Array.Empty<ReportParameterDefinition>());
                var storedIndependentTable=await tableStore.Create("گزارش دو جدول",tableCaptured.Identity,tableParameters,null);
                temporaryIndependent=storedIndependentTable.Guid;
                var tableReportPreview=new IndependentReportPreviewService(tableStore,tableResolver,designs,composedDesigns,policy,external,config,tableLookup,tableQueryLookup);
                var tableReportRows=Assert.Single((await tableReportPreview.Preview(storedIndependentTable.Guid,null)).Datasets).Rows;
                Assert.Equal(4,tableReportRows.Count);
                Assert.Equal(new string?[]{"RightOther",null,null},Assert.Single(tableReportRows.Where(r=>r[0]=="RightOther")));
                projectGrants[1].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>tableReportPreview.Preview(storedIndependentTable.Guid,null));}
                finally{projectGrants[1].IsDelete=false;await db.SaveChangesAsync();}
            }
            finally
            {
                config["Report:EnableIndependentDatasetDesigns"]=previousIndependentFlag;
                if(temporaryIndependent is Guid tableReportId)
                {
                    await db.IndependentReportDataset.Where(d=>d.ReportDesignGuid==tableReportId).ExecuteDeleteAsync();
                    await db.IndependentReportDesign.Where(d=>d.GUID==tableReportId).ExecuteDeleteAsync();
                }
                if(temporaryComposition is Guid tableCompositionId)
                    await db.ComposedReportDesign.Where(d=>d.GUID==tableCompositionId).ExecuteDeleteAsync();
                await source.ExecuteAsync("DELETE FROM dbo.LabProjects WHERE Title IN (N'RightOther',N'RightDeleted')");
            }
            var savedComposition=await composedDesigns.Create("طرح ترکیبی",definition,runtime);
            Assert.Equal("composition",savedComposition.SourceKind);Assert.False(savedComposition.RuntimeAvailable);
            Assert.Equal(first.RevisionGuid,savedComposition.Definition.Right.RevisionGuid);
            Assert.Equal(join.Projection.ToArray(),savedComposition.Definition.Projection.ToArray());
            Assert.Equal(combined.Columns.ToArray(),savedComposition.Columns.ToArray());
            var storedComposition=await db.ComposedReportDesign.AsNoTracking().SingleAsync(d=>d.GUID==savedComposition.Guid);
            Assert.Equal(projects.GUID,storedComposition.LeftTableGuid);
            Assert.Equal(first.RevisionGuid,storedComposition.RightRevisionGuid);
            Assert.Null(storedComposition.LeftRevisionGuid);Assert.Null(storedComposition.RightTableGuid);
            Assert.DoesNotContain("\"values\"",storedComposition.DefinitionJson,StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"sql\"",storedComposition.DefinitionJson,StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("12.34",storedComposition.SchemaJson);
            Assert.DoesNotContain("\"rows\"",storedComposition.SchemaJson,StringComparison.OrdinalIgnoreCase);
            await using(var fresh=new ApplicationDbContext(options,new AuthService(accessor)))
            {
                var freshPolicy=new ReportFieldPolicy(fresh,external);
                var freshStore=new CustomQueryDraftStore(fresh,freshPolicy,external,config);
                var freshComposition=new CustomQueryCompositionService(fresh,freshStore,freshPolicy,external,config,new CustomQueryMetadataVerifier(config));
                var freshDesigns=new ComposedReportDesignService(fresh,freshComposition,freshStore,freshPolicy,external,config);
                var loaded=await freshDesigns.Read(savedComposition.Guid,runtime);
                Assert.Equal(first.RevisionGuid,loaded.Definition.Right.RevisionGuid);
                Assert.Equal("امتیاز",loaded.Columns[2].Label);
                var restored=await freshDesigns.Preview(savedComposition.Guid,runtime);
                Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(restored.Rows.Where(r=>r[0]=="One")));
                Assert.Equal(new string?[]{"Two",null,null},Assert.Single(restored.Rows.Where(r=>r[0]=="Two")));
            }
            await source.ExecuteAsync("ALTER TABLE dbo.LabProjects ALTER COLUMN Title nvarchar(60) NOT NULL");
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Read(savedComposition.Guid,runtime));
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Preview(savedComposition.Guid,runtime));
            await source.ExecuteAsync("ALTER TABLE dbo.LabProjects ALTER COLUMN Title nvarchar(50) NOT NULL");
            Assert.Equal(2,(await composedDesigns.Preview(savedComposition.Guid,runtime)).Rows.Count);
            config["Report:EnableComposedReportDesigns"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Read(savedComposition.Guid,runtime));
            config["Report:EnableComposedReportDesigns"]="true";
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Read(savedComposition.Guid,runtime));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            var otherAuthor=DemoIdentityRoles.Roles.Single(r=>r.Code==102).Guid;
            config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
            accessor.HttpContext!.Request.Headers["UserRole"]="102";
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Preview(savedComposition.Guid,runtime));
            accessor.HttpContext.Request.Headers["UserRole"]="101";
            config["Report:CustomQueryAuthorRoles:1"]=null;
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Preview(savedComposition.Guid,new CompositionRuntimeValues(a.Values,new Dictionary<string,string?>())));

            // A second instance of the same query uses its own typed parameter values.
            var twoQueries=join with{
                Left=b with{InstanceGuid=aId},
                Right=b with{Values=new Dictionary<string,string?>{{"@min","13"}}},
                Projection=new[]{new DatasetColumnRef(aId,2),new DatasetColumnRef(bId,2)}};
            var independent=await composition.Preview(twoQueries);
            Assert.Equal(100,independent.Rows.Count);Assert.True(independent.HasMore);
            Assert.All(independent.Rows,r=>Assert.Equal(new string?[]{"12.34",null},r));
            var twoDefinition=new CompositionDefinition(1,DefinitionOf(twoQueries.Left),DefinitionOf(twoQueries.Right),
                twoQueries.JoinKind,twoQueries.Keys,twoQueries.Projection);
            var twoRuntime=new CompositionRuntimeValues(twoQueries.Left.Values,twoQueries.Right.Values);
            var savedTwo=await composedDesigns.Create("دو کوئری",twoDefinition,twoRuntime);
            var restoredTwo=await composedDesigns.Preview(savedTwo.Guid,twoRuntime);
            Assert.True(restoredTwo.HasMore);Assert.Equal(100,restoredTwo.Rows.Count);
            Assert.All(restoredTwo.Rows,r=>Assert.Equal(new string?[]{"12.34",null},r));
            var differentValues=await composedDesigns.Preview(savedTwo.Guid,
                twoRuntime with{Right=new Dictionary<string,string?>{{"@min","0.1"}}});
            Assert.All(differentValues.Rows,r=>Assert.Equal(new string?[]{"12.34","12.34"},r));

            // RPT-36B.3: complete composition reads preserve independent runtime values and left-join NULLs.
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime));
            config["Report:EnableTableFooterDatasetTotals"]="true";
            try
            {
                var fullTwo=await composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime);
                Assert.Equal(savedTwo.Guid,fullTwo.Design.Guid);
                Assert.Equal(savedTwo.Columns.ToArray(),fullTwo.Design.Columns.ToArray());
                Assert.Equal(104,fullTwo.Rows.Count);
                Assert.All(fullTwo.Rows,row=>Assert.Equal(new string?[]{"12.34",null},row));
                var fullBoth=await composedDesigns.ReadComplete(savedTwo.Guid,
                    twoRuntime with{Right=new Dictionary<string,string?>{{"@min","0.1"}}});
                Assert.Equal(104,fullBoth.Rows.Count);
                Assert.All(fullBoth.Rows,row=>Assert.Equal(new string?[]{"12.34","12.34"},row));
                Assert.Empty((await composedDesigns.ReadComplete(savedTwo.Guid,
                    twoRuntime with{Left=new Dictionary<string,string?>{{"@min","13"}}})).Rows);
                var fullJoin=await composedDesigns.ReadComplete(savedComposition.Guid,runtime);
                Assert.Equal(2,fullJoin.Rows.Count);
                Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(fullJoin.Rows.Where(row=>row[0]=="One")));
                Assert.Equal(new string?[]{"Two",null,null},Assert.Single(fullJoin.Rows.Where(row=>row[0]=="Two")));

                // Actual scoped results, not the truncated sample, supply footer math.
                var fullSchema=new IndependentDatasetSchema(Guid.NewGuid(),fullTwo.Design.Columns);
                var fullColumns=fullSchema.Columns.Select(col=>new TableLayoutColumn(Guid.NewGuid(),
                    TableLayoutField.From(col),120,"end")).ToArray();
                var fullTable=new ReportTableLayout(1,Guid.NewGuid(),fullSchema.DatasetGuid,fullColumns,
                    fullColumns.Select(col=>new TableHeaderNode(Guid.NewGuid(),"عنوان",col.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
                var fullFooter=new ReportTableFooter(1,fullTable.TableGuid,fullTable.DatasetGuid,"dataset",null,new[]{
                    new TableFooterRow(new[]{
                        new TableFooterCell(Guid.NewGuid(),fullColumns[0].ColumnGuid,1,"aggregate",Operation:"sum",ValueColumnGuid:fullColumns[0].ColumnGuid),
                        new TableFooterCell(Guid.NewGuid(),fullColumns[1].ColumnGuid,1,"aggregate",Operation:"count",ValueColumnGuid:fullColumns[1].ColumnGuid)
                    })
                });
                Assert.Equal(new[]{"1283.36","0"},ReportTableFooterContract.Evaluate(fullTable,fullSchema,fullFooter,
                    new TableFooterSnapshot(fullSchema.DatasetGuid,"dataset",null,true,fullTwo.Rows)).Cells.Select(cell=>cell.Value));
                projectGrants[1].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedComposition.Guid,runtime));}
                finally{projectGrants[1].IsDelete=false;await db.SaveChangesAsync();}
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime));}
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                await source.ExecuteAsync("ALTER TABLE dbo.LabProjects ALTER COLUMN Title nvarchar(60) NOT NULL");
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedComposition.Guid,runtime));}
                finally{await source.ExecuteAsync("ALTER TABLE dbo.LabProjects ALTER COLUMN Title nvarchar(50) NOT NULL");}
                using(var canceled=new CancellationTokenSource())
                {
                    canceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime,canceled.Token));
                }
                try
                {
                    await source.ExecuteAsync("""
                        WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n))
                        INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted)
                        SELECT 20000+a.n*1000+b.n*100+c.n*10+d.n,12.34,99,@org,0
                        FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d;
                        """,new{org});
                    await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime));
                    // RPT-36E.7b: stream both independently parameterized query
                    // instances without retaining the joined result population.
                    long streamed=0;
                    decimal sum=0;
                    ValueTask Collect(IReadOnlyList<string?> row,CancellationToken token)
                    {
                        token.ThrowIfCancellationRequested();
                        Assert.Equal(2,row.Count);
                        Assert.Null(row[1]);
                        sum+=decimal.Parse(row[0]!,System.Globalization.CultureInfo.InvariantCulture);
                        streamed++;
                        return ValueTask.CompletedTask;
                    }
                    await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.StreamRows(savedTwo.Guid,twoRuntime,Collect));
                    Assert.Equal(0L,streamed);
                    config["Report:EnableIndependentStreaming"]="true";
                    try
                    {
                        Assert.Equal(10104L,await composedDesigns.StreamRows(savedTwo.Guid,twoRuntime,Collect));
                        Assert.Equal(10104L,streamed);
                        Assert.Equal(124683.36m,sum);
                        long matched=0;
                        Assert.Equal(10104L,await composedDesigns.StreamRows(savedTwo.Guid,
                            twoRuntime with{Right=new Dictionary<string,string?>{{"@min","0.1"}}},(row,token)=>{
                                Assert.Equal(new string?[]{"12.34","12.34"},row.ToArray());
                                matched++;
                                return ValueTask.CompletedTask;
                            }));
                        Assert.Equal(10104L,matched);
                        var joined=new List<IReadOnlyList<string?>>();
                        Assert.Equal(2L,await composedDesigns.StreamRows(savedComposition.Guid,runtime,
                            (row,token)=>{joined.Add(row);return ValueTask.CompletedTask;}));
                        Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(joined.Where(row=>row[0]=="One")).ToArray());
                        Assert.Equal(new string?[]{"Two",null,null},Assert.Single(joined.Where(row=>row[0]=="Two")).ToArray());
                        var innerDesign=await composedDesigns.Create("طرح جریان داخلی",definition with{JoinKind="inner"},runtime);
                        try
                        {
                            var innerRows=new List<IReadOnlyList<string?>>();
                            Assert.Equal(1L,await composedDesigns.StreamRows(innerDesign.Guid,runtime,
                                (row,token)=>{innerRows.Add(row);return ValueTask.CompletedTask;}));
                            Assert.Equal(new string?[]{"One","1","12.34"},Assert.Single(innerRows).ToArray());
                        }
                        finally
                        {
                            // Restore the existing fixture's design population before
                            // the later list-count and paired HTTP assertions.
                            await db.ComposedReportDesign.Where(d=>d.GUID==innerDesign.Guid).ExecuteDeleteAsync();
                        }
                        using(var cancelStream=new CancellationTokenSource())
                        {
                            int delivered=0;
                            await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>composedDesigns.StreamRows(savedTwo.Guid,twoRuntime,
                                (row,token)=>{
                                    if(++delivered==3)cancelStream.Cancel();
                                    return ValueTask.CompletedTask;
                                },cancelStream.Token));
                            Assert.Equal(3,delivered);
                        }
                        int denied=0;
                        projectGrants[1].IsDelete=true;await db.SaveChangesAsync();
                        try
                        {
                            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.StreamRows(savedComposition.Guid,runtime,
                                (row,token)=>{denied++;return ValueTask.CompletedTask;}));
                            Assert.Equal(0,denied);
                        }
                        finally{projectGrants[1].IsDelete=false;await db.SaveChangesAsync();}
                        // Revoke the streaming capability during consumption:
                        // no successful completion count may leave this path.
                        int partial=0;
                        await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.StreamRows(savedTwo.Guid,twoRuntime,
                            (row,token)=>{
                                if(++partial==2)config["Report:EnableIndependentStreaming"]="false";
                                return ValueTask.CompletedTask;
                            }));
                        Assert.Equal(2,partial);
                    }
                    finally{config["Report:EnableIndependentStreaming"]="false";}
                    var unchangedPreview=await composedDesigns.Preview(savedTwo.Guid,twoRuntime);
                    Assert.Equal(100,unchangedPreview.Rows.Count);Assert.True(unchangedPreview.HasMore);
                }
                finally{await source.ExecuteAsync("DELETE FROM dbo.LabRows WHERE Id>=20000 AND Id<30000");}
            }
            finally{config["Report:EnableTableFooterDatasetTotals"]="false";}
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.ReadComplete(savedTwo.Guid,twoRuntime));

            // One report-level parameter supplies both pinned query instances through the actual restricted preview.
            var parameterTargets=ReportParameterContract.SqlTargets(aId,first.RevisionGuid,first.Draft)
                .Concat(ReportParameterContract.SqlTargets(bId,first.RevisionGuid,first.Draft)).ToArray();
            var threshold=new ReportParameterDefinition(Guid.NewGuid(),"minimumScore","decimal","single",true,
                new("حداقل امتیاز","number",0),"free",Array.Empty<ReportParameterOption>(),
                new("value",new[]{"0.1"}),parameterTargets.Select(t=>t.Binding).ToArray());
            var parameterDocument=new ReportParameterDocument(1,new[]{threshold});
            var sharedValues=ReportParameterContract.Bind(parameterDocument,parameterTargets,null,org);
            var sharedPreview=await composedDesigns.Preview(savedTwo.Guid,
                new CompositionRuntimeValues(sharedValues.SqlValues[aId],sharedValues.SqlValues[bId]));
            Assert.Equal(100,sharedPreview.Rows.Count);
            Assert.All(sharedPreview.Rows,r=>Assert.Equal(new string?[]{"12.34","12.34"},r));
            var changedValues=ReportParameterContract.Bind(parameterDocument,parameterTargets,
                new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"13"}))},org);
            var changedPreview=await composedDesigns.Preview(savedTwo.Guid,
                new CompositionRuntimeValues(changedValues.SqlValues[aId],changedValues.SqlValues[bId]));
            Assert.Empty(changedPreview.Rows);Assert.False(changedPreview.HasMore);

            // Persist shared parameters independently of the underlying immutable designs.
            var profiles=new ReportParameterProfileService(db,store,designs,composedDesigns,policy,external,config,new ReportParameterTableLookup(db,policy,external,store,config,new CustomQueryMetadataVerifier(config)),new ReportParameterQueryLookup(service,config,new CustomQueryMetadataVerifier(config)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("پارامتر مشترک","composition",savedTwo.Guid,parameterDocument,null));
            config["Report:EnableReportParameterProfiles"]="true";
            var profileTargets=await profiles.Targets("composition",savedTwo.Guid);
            Assert.Equal(2,profileTargets.Count);
            Assert.All(profileTargets,t=>Assert.Equal(first.RevisionGuid,t.Binding.RevisionGuid));
            Assert.Equal(parameterTargets.Select(t=>t.Binding).ToArray(),profileTargets.Select(t=>t.Binding).ToArray());
            var invalidProfile=parameterDocument with{Parameters=new[]{threshold with{
                Bindings=new[]{threshold.Bindings[0] with{RevisionGuid=third.RevisionGuid},threshold.Bindings[1]}}}};
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نسخه نامعتبر","composition",savedTwo.Guid,invalidProfile,null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("طرح نامعتبر","composition",Guid.NewGuid(),parameterDocument,null));
            var profile=await profiles.Create("پارامتر مشترک","composition",savedTwo.Guid,parameterDocument,
                new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"99.87654321"}))});
            Assert.False(profile.MetadataVerified);Assert.Equal(savedTwo.Guid,profile.DesignGuid);
            var storedProfile=await db.ReportParameterProfile.AsNoTracking().SingleAsync(p=>p.GUID==profile.Guid);
            Assert.Equal(savedTwo.Guid,storedProfile.ComposedDesignGuid);Assert.Null(storedProfile.QueryDesignGuid);
            Assert.Equal(role,storedProfile.OwnerRoleGuid);Assert.Equal(org,storedProfile.OrganizationGuid);
            Assert.DoesNotContain("99.87654321",storedProfile.DocumentJson);
            Assert.DoesNotContain("\"rows\"",storedProfile.DocumentJson,StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"sql\"",storedProfile.DocumentJson.Replace("\"kind\":\"sql\"",""),StringComparison.OrdinalIgnoreCase);
            var profilePage=await profiles.List("composition",savedTwo.Guid,1);
            Assert.Equal(profile.Guid,Assert.Single(profilePage.Items).Guid);
            Assert.Empty((await profiles.List("composition",savedComposition.Guid,1)).Items);
            Assert.False((await profiles.Open(profile.Guid)).MetadataVerified);

            var singleTargets=await profiles.Targets("query",design.Guid);
            var single=Assert.Single(singleTargets);
            Assert.Equal(design.Guid,single.Binding.DatasetGuid);Assert.Equal(first.RevisionGuid,single.Binding.RevisionGuid);
            var manualThreshold=threshold with{Id=Guid.NewGuid(),Key="scoreOption",ValueSource="manual",
                Presentation=new("حداقل امتیاز","select",0),
                Options=new[]{new ReportParameterOption("0.1","همه امتیازها"),new ReportParameterOption("13","بالاتر از ۱۳")},
                Bindings=new[]{single.Binding}};
            var singleDocument=new ReportParameterDocument(1,new[]{manualThreshold});
            var singleProfile=await profiles.Create("انتخاب امتیاز","query",design.Guid,singleDocument,null);
            Assert.Equal(design.Guid,singleProfile.DesignGuid);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(singleProfile.Guid,
                new[]{new ReportParameterInput(manualThreshold.Id,new("value",new[]{"999"}))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(profile.Guid,
                new[]{new ReportParameterInput(Guid.NewGuid(),new("value",new[]{"1"}))}));

            await using(var fresh=new ApplicationDbContext(options,new AuthService(accessor)))
            {
                var freshPolicy=new ReportFieldPolicy(fresh,external);
                var freshStore=new CustomQueryDraftStore(fresh,freshPolicy,external,config);
                var freshVerifier=new CustomQueryMetadataVerifier(config);
                var freshMetadata=new CustomQueryMetadataService(fresh,freshStore,freshPolicy,external,config,freshVerifier);
                var freshQueryDesigns=new QueryReportDesignService(fresh,freshMetadata,config);
                var freshComposition=new CustomQueryCompositionService(fresh,freshStore,freshPolicy,external,config,freshVerifier);
                var freshComposedDesigns=new ComposedReportDesignService(fresh,freshComposition,freshStore,freshPolicy,external,config);
                var freshProfiles=new ReportParameterProfileService(fresh,freshStore,freshQueryDesigns,freshComposedDesigns,freshPolicy,external,config,new ReportParameterTableLookup(fresh,freshPolicy,external,freshStore,config,freshVerifier),new ReportParameterQueryLookup(freshMetadata,config,freshVerifier));
                var reopened=await freshProfiles.Open(profile.Guid);
                Assert.Equal(first.RevisionGuid,reopened.Document.Parameters[0].Bindings[0].RevisionGuid);
                Assert.Equal("0.1",Assert.Single(reopened.Document.Parameters[0].Default!.Values));
                var defaultPreview=await freshProfiles.Preview(profile.Guid,null);
                Assert.True(defaultPreview.MetadataVerified);Assert.Equal(100,defaultPreview.Rows.Count);
                Assert.All(defaultPreview.Rows,r=>Assert.Equal(new string?[]{"12.34","12.34"},r));
                var emptyPreview=await freshProfiles.Preview(profile.Guid,
                    new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"13"}))});
                Assert.Empty(emptyPreview.Rows);
                var singlePreview=await freshProfiles.Preview(singleProfile.Guid,null);
                Assert.Equal(new[]{1,2},singlePreview.Columns.Select(x=>x.Ordinal));
                Assert.Equal(new[]{"تعداد","امتیاز"},singlePreview.Columns.Select(x=>x.Label));
                Assert.All(singlePreview.Rows,r=>Assert.Equal(new string?[]{"1","12.34"},r));
                Assert.Empty((await freshProfiles.Preview(singleProfile.Guid,
                    new[]{new ReportParameterInput(manualThreshold.Id,new("value",new[]{"13"}))})).Rows);
            }
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Open(profile.Guid));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(singleProfile.Guid,null));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
            accessor.HttpContext!.Request.Headers["UserRole"]="102";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Open(profile.Guid));
            accessor.HttpContext.Request.Headers["UserRole"]="101";
            config["Report:CustomQueryAuthorRoles:1"]=null;
            config["Report:EnableReportParameterProfiles"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(profile.Guid,null));
            // The profile feature is opt-in; previously saved designs continue to preview directly.
            Assert.Equal(100,(await composedDesigns.Preview(savedTwo.Guid,twoRuntime)).Rows.Count);
            config["Report:EnableReportParameterProfiles"]="true";
            Assert.Equal(2,await db.ReportParameterProfile.CountAsync());


            Assert.Equal(2,await db.ComposedReportDesign.CountAsync());

            await source.ExecuteAsync("""
                DECLARE @i int=3;
                WHILE @i<=105
                BEGIN
                    INSERT dbo.LabProjects VALUES(@i,N'Project',@org,0);
                    SET @i=@i+1;
                END;
                """,new{org});
            var cappedJoin=await composition.Preview(join);
            Assert.Equal(100,cappedJoin.Rows.Count);Assert.True(cappedJoin.HasMore);

            // Table-backed options use a separate registered source, not a report's projection.
            var lookupTable=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="گزینه‌ها",EnName="LabLookupOptions",Schema="dbo",KeyName="NumberValue",CreatedByIP="",LastModifiedByIP=""};
            var lookupFields=new[]{("NumberValue","عدد","int"),("IdentifierValue","شناسه","identifier"),("DateValue","تاریخ","date")}
                .Select(x=>new Field{TableGUID=lookupTable.GUID,EnName=x.Item1,Name=x.Item2,FieldType=x.Item3,CreatedByIP="",LastModifiedByIP=""}).ToArray();
            var lookupGrants=lookupFields.Select(x=>new Permission{FieldGuid=x.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
            db.Add(lookupTable);db.AddRange(lookupFields);db.AddRange(lookupGrants);await db.SaveChangesAsync();
            var identifier=Guid.NewGuid();var secondIdentifier=Guid.NewGuid();var excludedIdentifier=Guid.NewGuid();
            var otherOrg=Guid.NewGuid();
            await source.ExecuteAsync("""
                CREATE TABLE dbo.LabLookupOptions(NumberValue int NULL, IdentifierValue uniqueidentifier NULL, DateValue date NULL,
                    OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL);
                DECLARE @i int=1;
                WHILE @i<=105
                BEGIN
                    INSERT dbo.LabLookupOptions VALUES(@i,@identifier,'2026-03-21',@org,0);
                    SET @i=@i+1;
                END;
                INSERT dbo.LabLookupOptions VALUES
                    (1,@identifier,'2026-03-21',@org,0),
                    (105,@secondIdentifier,'2026-03-22',@org,0),
                    (NULL,NULL,NULL,@org,0),
                    (900,@excludedIdentifier,'2026-03-23',@otherOrg,0),
                    (901,@excludedIdentifier,'2026-03-24',@org,1);
                """,new{org,otherOrg,identifier,secondIdentifier,excludedIdentifier});
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabLookupOptions TO "+principal);
            var lookup=new ReportParameterTableLookup(db,policy,external,store,config,new CustomQueryMetadataVerifier(config));
            var numberSource=new ReportParameterTableSource(lookupTable.GUID,lookupFields[0].GUID,"integer");
            var identifierSource=new ReportParameterTableSource(lookupTable.GUID,lookupFields[1].GUID,"identifier");
            var dateSource=new ReportParameterTableSource(lookupTable.GUID,lookupFields[2].GUID,"date");
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource));
            config["Report:EnableParameterTableLookups"]="true";
            var firstPage=await lookup.Options(catalog.GUID,numberSource);
            var secondPage=await lookup.Options(catalog.GUID,numberSource,2);
            var thirdPage=await lookup.Options(catalog.GUID,numberSource,3);
            Assert.Equal(1,firstPage.Page);Assert.True(firstPage.HasMore);Assert.True(secondPage.HasMore);Assert.False(thirdPage.HasMore);
            Assert.Equal(Enumerable.Range(1,105).Select(n=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                firstPage.Options.Concat(secondPage.Options).Concat(thirdPage.Options).Select(o=>o.Value));
            Assert.All(firstPage.Options,o=>Assert.Equal(o.Value,o.Label));
            Assert.Empty((await lookup.Options(catalog.GUID,numberSource,4)).Options);
            await lookup.RequireValue(catalog.GUID,numberSource,"105");
            await lookup.RequireValue(catalog.GUID,numberSource,"+1");
            foreach(var invalid in new[]{"0","900","901","1 OR 1=1","2147483648"})
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,invalid));
            var identifiers=await lookup.Options(catalog.GUID,identifierSource);
            Assert.Equal(2,identifiers.Options.Count);
            Assert.Contains(identifiers.Options,o=>o.Value==identifier.ToString("D"));
            Assert.Contains(identifiers.Options,o=>o.Value==secondIdentifier.ToString("D"));
            await lookup.RequireValue(catalog.GUID,identifierSource,secondIdentifier.ToString("D"));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,identifierSource,excludedIdentifier.ToString("D")));
            var dates=await lookup.Options(catalog.GUID,dateSource);
            Assert.Equal(new[]{"2026-03-21","2026-03-22"},dates.Options.Select(o=>o.Value));
            await lookup.RequireValue(catalog.GUID,dateSource,"2026-03-22");
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,dateSource,"2026-03-24"));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource,0));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource,10001));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(Guid.NewGuid(),numberSource));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource with{FieldGuid=projectId.GUID}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource with{Type="identifier"}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource with{Type="text"}));
            config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
            Assert.Equal("900",Assert.Single((await lookup.Options(catalog.GUID,numberSource)).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,"105"));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,"1"));
            lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();
            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabLookupOptions FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,"1"));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabLookupOptions TO "+principal);
            lookupTable.EnableOrgLocationFilter=false;await db.SaveChangesAsync();
            await lookup.RequireValue(catalog.GUID,numberSource,"900");
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,"901"));
            lookupTable.EnableOrgLocationFilter=null;await db.SaveChangesAsync();
            config["Report:EnableParameterTableLookups"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,numberSource,"1"));

            // Persist only the lookup descriptor; use the existing pinned integer query as target.
            var integerDesign=await designs.Create("طرح انتخاب شناسه",nullable.QueryGuid,nullable.RevisionGuid,new[]{1},
                new Dictionary<string,string?>{{"@id","105"}});
            var integerTarget=Assert.Single(await profiles.Targets("query",integerDesign.Guid));
            var dynamicParameter=new ReportParameterDefinition(Guid.NewGuid(),"selectedId","integer","single",true,
                new("شناسه","select",0),"table",Array.Empty<ReportParameterOption>(),
                new("value",new[]{"105"}),new[]{integerTarget.Binding},numberSource);
            var dynamicDocument=new ReportParameterDocument(1,new[]{dynamicParameter});
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("غیرفعال","query",integerDesign.Guid,dynamicDocument,null));
            config["Report:EnableParameterTableLookups"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نامعتبر","query",integerDesign.Guid,
                dynamicDocument with{Parameters=new[]{dynamicParameter with{TableSource=identifierSource}}},null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نامعتبر","query",integerDesign.Guid,
                dynamicDocument with{Parameters=new[]{dynamicParameter with{Default=new("value",new[]{"900"})}}},
                new[]{new ReportParameterInput(dynamicParameter.Id,new("value",new[]{"1"}))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نامعتبر","query",integerDesign.Guid,
                dynamicDocument,new[]{new ReportParameterInput(dynamicParameter.Id,new("value",new[]{"901"}))}));
            var dynamicProfile=await profiles.Create("گزینه‌های جدول","query",integerDesign.Guid,dynamicDocument,null);
            Assert.Equal(numberSource,Assert.Single((await profiles.Open(dynamicProfile.Guid)).Document.Parameters).TableSource);
            var savedDynamicRow=await db.ReportParameterProfile.AsNoTracking().SingleAsync(p=>p.GUID==dynamicProfile.Guid);
            Assert.DoesNotContain("2026-03-21",savedDynamicRow.DocumentJson);
            Assert.Empty(Assert.Single(dynamicProfile.Document.Parameters).Options);
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(dynamicProfile.Guid,null)).Rows)));
            Assert.Null(Assert.Single(Assert.Single((await profiles.Preview(dynamicProfile.Guid,
                new[]{new ReportParameterInput(dynamicParameter.Id,new("value",new[]{"2"}))})).Rows)));
            Assert.Equal("101",(await profiles.SavedOptions(dynamicProfile.Guid,dynamicParameter.Id,3)).Options[0].Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(dynamicProfile.Guid,Guid.NewGuid(),1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Options("query",integerDesign.Guid,numberSource with{FieldGuid=projectId.GUID},1));
            await source.ExecuteAsync("UPDATE dbo.LabLookupOptions SET IsDeleted=1 WHERE NumberValue=105 AND OrgLocationGUID=@org",new{org});
            // Even an override cannot hide an invalid persisted default.
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(dynamicProfile.Guid,
                new[]{new ReportParameterInput(dynamicParameter.Id,new("value",new[]{"1"}))}));
            await source.ExecuteAsync("UPDATE dbo.LabLookupOptions SET IsDeleted=0 WHERE NumberValue=105 AND OrgLocationGUID=@org",new{org});
            lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(dynamicProfile.Guid,null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(dynamicProfile.Guid,dynamicParameter.Id,1));
            lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();
            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabLookupOptions FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(dynamicProfile.Guid,null));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabLookupOptions TO "+principal);
            var optionalQuery=await store.Create(new(1,catalog.GUID,"اختیاری","SELECT Id FROM dbo.LabRows WHERE Id = @id",
                new[]{new CustomQueryParameter("@id","شناسه","integer",false,"user")}));
            var optionalDesign=await designs.Create("طرح اختیاری",optionalQuery.QueryGuid,optionalQuery.RevisionGuid,new[]{1},
                new Dictionary<string,string?>{{"@id",null}});
            var optionalTarget=Assert.Single(await profiles.Targets("query",optionalDesign.Guid));
            var optionalParameter=dynamicParameter with{Id=Guid.NewGuid(),Required=false,Default=null,Bindings=new[]{optionalTarget.Binding}};
            var optionalProfile=await profiles.Create("گزینه اختیاری","query",optionalDesign.Guid,new(1,new[]{optionalParameter}),null);
            Assert.Empty((await profiles.Preview(optionalProfile.Guid,null)).Rows);
            lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(optionalProfile.Guid,null));
            lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();

            // The option label is independent of the value. Only currently granted, scoped rows qualify.
            await source.ExecuteAsync("ALTER TABLE dbo.LabLookupOptions ADD LabelValue nvarchar(80) NULL, LongLabel nvarchar(max) NULL;");
            await source.ExecuteAsync("""
                UPDATE dbo.LabLookupOptions SET LabelValue=CASE NumberValue
                    WHEN 1 THEN N' Alpha ' WHEN 2 THEN N'پروژه 100% [A]' WHEN 3 THEN NULL WHEN 4 THEN N'   '
                    WHEN 5 THEN N'Alpha' WHEN 105 THEN N'پروژه نهایی'
                    WHEN 900 THEN N'محرمانه' WHEN 901 THEN N'محرمانه' ELSE N'Other' END;
                INSERT dbo.LabLookupOptions(NumberValue,IdentifierValue,DateValue,OrgLocationGUID,IsDeleted,LabelValue)
                    VALUES(1,@identifier,'2026-03-21',@org,0,N'Zulu'),
                          (1,@identifier,'2026-03-21',@org,1,N'Aardvark'),
                          (1,@identifier,'2026-03-21',@otherOrg,0,N'Aardvark');
                """,new{identifier,org,otherOrg});
            var labelField=new Field{TableGUID=lookupTable.GUID,EnName="LabelValue",Name="عنوان",FieldType="text",CreatedByIP="",LastModifiedByIP=""};
            var longLabelField=new Field{TableGUID=lookupTable.GUID,EnName="LongLabel",Name="عنوان بلند",FieldType="text",CreatedByIP="",LastModifiedByIP=""};
            var labelGrant=new Permission{FieldGuid=labelField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
            var longLabelGrant=new Permission{FieldGuid=longLabelField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
            db.AddRange(labelField,longLabelField);db.AddRange(labelGrant,longLabelGrant);await db.SaveChangesAsync();
            var labelledSource=numberSource with{DisplayFieldGuid=labelField.GUID};
            var labelledPage=await lookup.Options(catalog.GUID,labelledSource);
            Assert.Equal(new ReportParameterOption("1","Alpha"),labelledPage.Options[0]);
            Assert.Equal(new ReportParameterOption("2","پروژه 100% [A]"),labelledPage.Options[1]);
            Assert.Equal(new ReportParameterOption("5","Alpha"),labelledPage.Options[2]);
            Assert.True(labelledPage.HasMore);
            var alpha=await lookup.Options(catalog.GUID,labelledSource,search:" Alpha ");
            Assert.Equal(new[]{"1","5"},alpha.Options.Select(o=>o.Value));Assert.False(alpha.HasMore);
            Assert.Equal("2",Assert.Single((await lookup.Options(catalog.GUID,labelledSource,search:"%")).Options).Value);
            Assert.Equal("2",Assert.Single((await lookup.Options(catalog.GUID,labelledSource,search:"[A]")).Options).Value);
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,search:"_")).Options);
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,search:"محرمانه")).Options);
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,search:"Zulu")).Options);
            Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,numberSource,search:"105")).Options).Value);
            Assert.Equal("2026-03-22",Assert.Single((await lookup.Options(catalog.GUID,dateSource,search:"03-22")).Options).Value);
            await lookup.RequireValue(catalog.GUID,labelledSource,"105");
            foreach(var badValue in new[]{"3","4","900","901"})
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,labelledSource,badValue));
            foreach(var badField in new[]{Guid.Empty,numberSource.FieldGuid,lookupFields[2].GUID,projectId.GUID,longLabelField.GUID})
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,labelledSource with{DisplayFieldGuid=badField}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,labelledSource,search:new string('a',129)));
            var labelledParameter=dynamicParameter with{Id=Guid.NewGuid(),TableSource=labelledSource};
            var labelledProfile=await profiles.Create("گزینه‌های عنوان‌دار","query",integerDesign.Guid,new(1,new[]{labelledParameter}),null);
            Assert.Equal(labelledSource,Assert.Single((await profiles.Open(labelledProfile.Guid)).Document.Parameters).TableSource);
            Assert.Equal("105",Assert.Single((await profiles.SavedOptions(labelledProfile.Guid,labelledParameter.Id,1,search:"نهایی")).Options).Value);
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(labelledProfile.Guid,null)).Rows)));
            labelGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(labelledProfile.Guid,labelledParameter.Id,1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(labelledProfile.Guid,null));
            // The previous same-column profile does not depend on the display grant.
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(dynamicProfile.Guid,null)).Rows)));
            labelGrant.IsDelete=false;await db.SaveChangesAsync();
            await source.ExecuteAsync("UPDATE dbo.LabLookupOptions SET LabelValue=NULL WHERE NumberValue=105 AND OrgLocationGUID=@org",new{org});
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(labelledProfile.Guid,null));
            await source.ExecuteAsync("UPDATE dbo.LabLookupOptions SET LabelValue=N'پروژه نهایی' WHERE NumberValue=105 AND OrgLocationGUID=@org",new{org});

            // Query-backed options must not be derived from the bounded query preview.
            var optionDraft=new CustomQueryDraft(1,catalog.GUID,"گزینه‌های کوئری",
                "SELECT NumberValue AS [value], LabelValue AS [display], IdentifierValue AS [identifier], DateValue AS [day] FROM dbo.LabLookupOptions",
                Array.Empty<CustomQueryParameter>());
            var optionQuery=await store.Create(optionDraft);
            var queryLookup=new ReportParameterQueryLookup(service,config,new CustomQueryMetadataVerifier(config));
            var queryNumber=new ReportParameterQuerySource(optionQuery.QueryGuid,optionQuery.RevisionGuid,1,"integer");
            var queryLabelled=queryNumber with{DisplayOrdinal=2};
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber));
            config["Report:EnableParameterQueryLookups"]="true";
            var queryFirst=await queryLookup.Options(catalog.GUID,queryNumber);
            var querySecond=await queryLookup.Options(catalog.GUID,queryNumber,2);
            var queryThird=await queryLookup.Options(catalog.GUID,queryNumber,3);
            Assert.True(queryFirst.HasMore);Assert.True(querySecond.HasMore);Assert.False(queryThird.HasMore);
            Assert.Equal(Enumerable.Range(1,105).Select(n=>n.ToString(System.Globalization.CultureInfo.InvariantCulture)),
                queryFirst.Options.Concat(querySecond.Options).Concat(queryThird.Options).Select(o=>o.Value));
            Assert.Equal((await lookup.Options(catalog.GUID,labelledSource)).Options.ToArray(),
                (await queryLookup.Options(catalog.GUID,queryLabelled)).Options.ToArray());
            Assert.Equal(new ReportParameterOption("2","پروژه 100% [A]"),
                Assert.Single((await queryLookup.Options(catalog.GUID,queryLabelled,search:"%")).Options));
            Assert.Empty((await queryLookup.Options(catalog.GUID,queryLabelled,search:"محرمانه")).Options);
            Assert.Empty((await queryLookup.Options(catalog.GUID,queryLabelled,search:"Zulu")).Options);
            await queryLookup.VerifyValues(catalog.GUID,queryLabelled,new[]{"1","105"});
            await queryLookup.VerifyValues(catalog.GUID,queryLabelled,Array.Empty<string>());
            foreach(var badValue in new[]{"3","4","900","901","1 OR 1=1"})
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,queryLabelled,new[]{badValue}));
            var queryIdentifier=queryNumber with{ValueOrdinal=3,Type="identifier"};
            Assert.Equal(2,(await queryLookup.Options(catalog.GUID,queryIdentifier)).Options.Count);
            await queryLookup.VerifyValues(catalog.GUID,queryIdentifier,new[]{secondIdentifier.ToString("D")});
            var queryDate=queryNumber with{ValueOrdinal=4,Type="date"};
            Assert.Equal(new[]{"2026-03-21","2026-03-22"},(await queryLookup.Options(catalog.GUID,queryDate)).Options.Select(o=>o.Value));
            await queryLookup.VerifyValues(catalog.GUID,queryDate,new[]{"2026-03-22"});
            foreach(var badSource in new[]{queryNumber with{ValueOrdinal=0},queryNumber with{ValueOrdinal=5},
                queryNumber with{Type="date"},queryNumber with{DisplayOrdinal=1},queryNumber with{DisplayOrdinal=3},
                queryNumber with{DisplayOrdinal=5},queryNumber with{RevisionGuid=Guid.NewGuid()},
                queryNumber with{QueryGuid=Guid.NewGuid()},queryNumber with{Type="text"}})
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,badSource));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(Guid.NewGuid(),queryNumber));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber,0));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber,search:new string('x',129)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,queryNumber,new[]{"1","2","3"}));

            var nextOptionRevision=await store.Save(optionQuery.QueryGuid,optionQuery.RevisionGuid,optionDraft with{
                Sql="SELECT LabelValue AS [display], NumberValue AS [value] FROM dbo.LabLookupOptions"});
            Assert.Equal("105",Assert.Single((await queryLookup.Options(catalog.GUID,queryLabelled,search:"نهایی")).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryLabelled with{RevisionGuid=nextOptionRevision.RevisionGuid}));
            var nextDescriptor=queryLabelled with{RevisionGuid=nextOptionRevision.RevisionGuid,ValueOrdinal=2,DisplayOrdinal=1};
            Assert.Equal("105",Assert.Single((await queryLookup.Options(catalog.GUID,nextDescriptor,search:"نهایی")).Options).Value);
            var aggregateOption=await store.Create(new(1,catalog.GUID,"تعداد گروه",
                "SELECT COUNT(NumberValue) AS Total FROM dbo.LabLookupOptions GROUP BY NumberValue",Array.Empty<CustomQueryParameter>()));
            var aggregateDescriptor=new ReportParameterQuerySource(aggregateOption.QueryGuid,aggregateOption.RevisionGuid,1,"integer");
            Assert.Contains((await queryLookup.Options(catalog.GUID,aggregateDescriptor)).Options,o=>o.Value=="2");
            var userOption=await store.Create(new(1,catalog.GUID,"دارای ورودی",
                "SELECT NumberValue FROM dbo.LabLookupOptions WHERE NumberValue >= @min",
                new[]{new CustomQueryParameter("@min","حداقل","integer",false,"user")}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,
                new ReportParameterQuerySource(userOption.QueryGuid,userOption.RevisionGuid,1,"integer")));

            // Explicit parent context is a separate internal path; legacy callers cannot supply it accidentally.
            var boundOptionDraft=new CustomQueryDraft(1,catalog.GUID,"محدوده گزینه‌ها",
                "SELECT NumberValue AS [value], LabelValue AS [display] FROM dbo.LabLookupOptions WHERE NumberValue >= @min AND NumberValue <= @max",
                new[]{new CustomQueryParameter("@min","حداقل","integer",true,"user"),
                      new CustomQueryParameter("@max","حداکثر","integer",false,"user")});
            var boundOption=await store.Create(boundOptionDraft);
            var boundDescriptor=new ReportParameterQuerySource(boundOption.QueryGuid,boundOption.RevisionGuid,1,"integer",2);
            QueryLookupInput[] BoundInputs(string? min,string? max)=>new[]{
                new QueryLookupInput("@MIN","integer",min),new QueryLookupInput("@max","integer",max)};
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("100","105")));
            config["Report:EnableParameterQueryInputBindings"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,boundDescriptor));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Columns(catalog.GUID,boundOption.QueryGuid,boundOption.RevisionGuid));
            var boundColumns=await queryLookup.BoundColumns(catalog.GUID,boundOption.QueryGuid,boundOption.RevisionGuid,BoundInputs("100","105"));
            Assert.True(boundColumns.MetadataVerified);Assert.False(boundColumns.ExecutionAllowed);
            Assert.Equal(new[]{56,231},boundColumns.Columns.Select(x=>x.SqlType));
            var boundedOptions=await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("100","105"));
            Assert.Equal(new[]{"100","101","102","103","104","105"},boundedOptions.Options.Select(o=>o.Value));
            Assert.False(boundedOptions.HasMore);
            Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),
                Assert.Single((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("100","105"),search:"نهایی")).Options));
            Assert.Equal("2",Assert.Single((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("1","5"),search:"%")).Options).Value);
            await queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100","105"),new[]{"100","105"});
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100","104"),new[]{"105"}));
            Assert.Empty((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("100",null))).Options);
            await queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100",null),Array.Empty<string>());
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100",null),new[]{"105"}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs(null,"105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("1 OR 1=1","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(catalog.GUID,boundDescriptor,new[]{new QueryLookupInput("@min","integer","1")}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(catalog.GUID,boundDescriptor,new[]{
                new QueryLookupInput("@min","integer","1"),new QueryLookupInput("@MAX","text","105")}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.BoundOptions(Guid.NewGuid(),boundDescriptor,BoundInputs("100","105")));
            Assert.Empty((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("900","901"))).Options);
            var changedBoundRevision=await store.Save(boundOption.QueryGuid,boundOption.RevisionGuid,boundOptionDraft with{
                Sql="SELECT NumberValue AS [value], LabelValue AS [display] FROM dbo.LabLookupOptions WHERE NumberValue >= @min AND NumberValue < @max"});
            Assert.Equal("105",Assert.Single((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor,BoundInputs("105","105"))).Options).Value);
            Assert.Empty((await queryLookup.BoundOptions(catalog.GUID,boundDescriptor with{RevisionGuid=changedBoundRevision.RevisionGuid},BoundInputs("105","105"))).Options);
            labelGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100",null),Array.Empty<string>()));
            labelGrant.IsDelete=false;await db.SaveChangesAsync();
            config["Report:EnableParameterQueryInputBindings"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyBoundValues(catalog.GUID,boundDescriptor,BoundInputs("100","105"),new[]{"105"}));
            Assert.Equal("105",Assert.Single((await queryLookup.Options(catalog.GUID,queryLabelled,search:"نهایی")).Options).Value);


            var longOption=await store.Create(new(1,catalog.GUID,"عنوان نامحدود",
                "SELECT NumberValue, LongLabel FROM dbo.LabLookupOptions",Array.Empty<CustomQueryParameter>()));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,
                new ReportParameterQuerySource(longOption.QueryGuid,longOption.RevisionGuid,1,"integer",2)));

            var orgOptionField=new Field{TableGUID=lookupTable.GUID,EnName="OrgLocationGUID",Name="سازمان",FieldType="identifier",CreatedByIP="",LastModifiedByIP=""};
            var orgOptionGrant=new Permission{FieldGuid=orgOptionField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
            db.Add(orgOptionField);db.Add(orgOptionGrant);await db.SaveChangesAsync();
            var systemOption=await store.Create(new(1,catalog.GUID,"ورودی سیستمی",
                "SELECT NumberValue FROM dbo.LabLookupOptions WHERE OrgLocationGUID = @CurrentOrgLocationGUID",
                new[]{new CustomQueryParameter("@CurrentOrgLocationGUID","سازمان","identifier",true,"system")}));
            var systemDescriptor=new ReportParameterQuerySource(systemOption.QueryGuid,systemOption.RevisionGuid,1,"integer");
            Assert.Equal("105",Assert.Single((await queryLookup.Options(catalog.GUID,systemDescriptor,search:"105")).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,systemDescriptor,new[]{"900"}));
            orgOptionGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,systemDescriptor));

            accessor.HttpContext!.Request.Headers["UserRole"]="102";
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber));
            accessor.HttpContext.Request.Headers["UserRole"]="101";
            config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            labelGrant.IsDelete=true;await db.SaveChangesAsync();
            // The complete pinned projection, including its nonselected columns, must be authorized.
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryNumber));
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,queryLabelled,Array.Empty<string>()));
            labelGrant.IsDelete=false;await db.SaveChangesAsync();
            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabLookupOptions FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,queryLabelled,new[]{"105"}));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabLookupOptions TO "+principal);
            config["Report:EnableParameterQueryLookups"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,queryLabelled));
            Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,labelledSource,search:"نهایی")).Options).Value);

            // A Query descriptor is persisted independently of the report's target query.
            var queryParameter=labelledParameter with{Id=Guid.NewGuid(),ValueSource="query",TableSource=null,QuerySource=queryLabelled};
            var queryDocument=new ReportParameterDocument(1,new[]{queryParameter});
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("غیرفعال","query",integerDesign.Guid,queryDocument,null));
            config["Report:EnableParameterQueryLookups"]="true";
            var queryColumns=await profiles.QuerySourceColumns("query",integerDesign.Guid,optionQuery.QueryGuid,optionQuery.RevisionGuid);
            Assert.True(queryColumns.MetadataVerified);Assert.False(queryColumns.ExecutionAllowed);
            Assert.Equal(new[]{56,231,36,40},queryColumns.Columns.Select(x=>x.SqlType));
            Assert.Equal("ستون 1",queryColumns.Columns[0].Label);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.QuerySourceColumns("query",integerDesign.Guid,userOption.QueryGuid,userOption.RevisionGuid));
            Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),
                Assert.Single((await profiles.QueryOptions("query",integerDesign.Guid,queryLabelled,1,search:"نهایی")).Options));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("هر دو منبع","query",integerDesign.Guid,
                new(1,new[]{queryParameter with{TableSource=labelledSource}}),null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نوع نادرست","query",integerDesign.Guid,
                new(1,new[]{queryParameter with{QuerySource=queryIdentifier}}),null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("پیش‌فرض نامعتبر","query",integerDesign.Guid,
                new(1,new[]{queryParameter with{Default=new("value",new[]{"900"})}}),
                new[]{new ReportParameterInput(queryParameter.Id,new("value",new[]{"1"}))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نمونه نامعتبر","query",integerDesign.Guid,queryDocument,
                new[]{new ReportParameterInput(queryParameter.Id,new("value",new[]{"3"}))}));
            Assert.True((await profiles.Validate("query",integerDesign.Guid,queryDocument,null)).Valid);
            var queryProfile=await profiles.Create("گزینه‌های کوئری","query",integerDesign.Guid,queryDocument,
                new[]{new ReportParameterInput(queryParameter.Id,new("value",new[]{"2"}))});
            Assert.Equal(queryLabelled,Assert.Single((await profiles.Open(queryProfile.Guid)).Document.Parameters).QuerySource);
            Assert.Empty(Assert.Single(queryProfile.Document.Parameters).Options);
            Assert.Null(Assert.Single(queryProfile.Document.Parameters).TableSource);
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(queryProfile.Guid,null)).Rows)));
            Assert.Null(Assert.Single(Assert.Single((await profiles.Preview(queryProfile.Guid,
                new[]{new ReportParameterInput(queryParameter.Id,new("value",new[]{"2"}))})).Rows)));
            Assert.Equal("105",Assert.Single((await profiles.SavedOptions(queryProfile.Guid,queryParameter.Id,1,search:"نهایی")).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(queryProfile.Guid,queryParameter.Id,1,
                inputs:new[]{new ReportParameterInput(queryParameter.Id,new("value",new[]{"1"}))}));
            var optionalQueryParameter=optionalParameter with{Id=Guid.NewGuid(),ValueSource="query",TableSource=null,QuerySource=queryLabelled};
            var optionalQueryProfile=await profiles.Create("کوئری اختیاری","query",optionalDesign.Guid,new(1,new[]{optionalQueryParameter}),null);
            Assert.Empty((await profiles.Preview(optionalQueryProfile.Guid,null)).Rows);
            labelGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(optionalQueryProfile.Guid,null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(queryProfile.Guid,null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(queryProfile.Guid,queryParameter.Id,1));
            labelGrant.IsDelete=false;await db.SaveChangesAsync();
            config["Report:EnableParameterQueryLookups"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(queryProfile.Guid,null));
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(labelledProfile.Guid,null)).Rows)));

            // Cascading options are scoped by typed parent values before label grouping.
            await source.ExecuteAsync("""
                ALTER TABLE dbo.LabLookupOptions ADD ParentValue int NULL, RegionValue int NULL;
                """);
            await source.ExecuteAsync("""
                UPDATE dbo.LabLookupOptions SET ParentValue=CASE NumberValue
                    WHEN 2 THEN 1 WHEN 5 THEN 1 WHEN 6 THEN 2 WHEN 100 THEN 6 WHEN 105 THEN 5
                    WHEN 900 THEN 5 WHEN 901 THEN 5 ELSE 99 END,
                    RegionValue=CASE WHEN NumberValue IN (2,105,900,901) THEN 1 ELSE 2 END;
                """);
            var parentField=new Field{TableGUID=lookupTable.GUID,EnName="ParentValue",Name="والد",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
            var regionField=new Field{TableGUID=lookupTable.GUID,EnName="RegionValue",Name="منطقه",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
            var parentGrant=new Permission{FieldGuid=parentField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
            var regionGrant=new Permission{FieldGuid=regionField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
            db.AddRange(parentField,regionField);db.AddRange(parentGrant,regionGrant);await db.SaveChangesAsync();
            ParameterCascadeCondition[] ChildConditions(string? parent,string? region)=>new[]{
                new ParameterCascadeCondition(parentField.GUID,"integer",parent),new ParameterCascadeCondition(regionField.GUID,"integer",region)};
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,labelledSource,conditions:ChildConditions("5","1")));
            config["Report:EnableParameterCascades"]="true";
            var childOptions=await lookup.Options(catalog.GUID,labelledSource,conditions:ChildConditions("5","1"));
            Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(childOptions.Options));
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,conditions:ChildConditions("5","2"))).Options);
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,conditions:ChildConditions(null,"1"))).Options);
            Assert.Empty((await lookup.Options(catalog.GUID,labelledSource,search:"Alpha",conditions:ChildConditions("5","1"))).Options);
            Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,labelledSource,search:"نهایی",conditions:ChildConditions("5","1"))).Options).Value);
            await lookup.VerifyValues(catalog.GUID,labelledSource,new[]{"105"},conditions:ChildConditions("5","1"));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.VerifyValues(catalog.GUID,labelledSource,new[]{"105"},conditions:ChildConditions("5","2")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.VerifyValues(catalog.GUID,labelledSource,new[]{"105"},conditions:ChildConditions(null,"1")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,labelledSource,
                conditions:new[]{new ParameterCascadeCondition(parentField.GUID,"identifier",Guid.NewGuid().ToString("D"))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,labelledSource,
                conditions:new[]{new ParameterCascadeCondition(projectId.GUID,"integer","1")}));

            var cascadeQuery=await store.Create(new(1,catalog.GUID,"وابسته","SELECT Id FROM dbo.LabRows WHERE Id >= @region AND Id >= @area AND Id = @id",
                new[]{new CustomQueryParameter("@region","منطقه","integer",true,"user"),
                      new CustomQueryParameter("@area","ناحیه","integer",true,"user"),
                      new CustomQueryParameter("@id","شناسه","integer",true,"user")}));
            var cascadeDesign=await designs.Create("طرح وابسته",cascadeQuery.QueryGuid,cascadeQuery.RevisionGuid,new[]{1},
                new Dictionary<string,string?>{{"@region","1"},{"@area","5"},{"@id","105"}});
            var cascadeTargets=await profiles.Targets("query",cascadeDesign.Guid);
            ReportParameterBinding CascadeBinding(string name)=>cascadeTargets.Single(t=>t.Binding.SqlParameter==name).Binding;
            var regionParameter=dynamicParameter with{Id=Guid.NewGuid(),Key="region",Default=new("value",new[]{"1"}),
                Bindings=new[]{CascadeBinding("@region")}};
            var areaParameter=dynamicParameter with{Id=Guid.NewGuid(),Key="area",Default=null,
                Bindings=new[]{CascadeBinding("@area")},Dependencies=new[]{new ReportParameterDependency(regionParameter.Id,parentField.GUID)}};
            var childParameter=labelledParameter with{Id=Guid.NewGuid(),Key="child",Default=null,Bindings=new[]{CascadeBinding("@id")},
                Dependencies=new[]{new ReportParameterDependency(areaParameter.Id,parentField.GUID),new ReportParameterDependency(regionParameter.Id,regionField.GUID)}};
            // Presentation order is deliberately reversed; actual validation must start with the parent.
            var cascadeDocument=new ReportParameterDocument(1,new[]{childParameter,areaParameter,regionParameter});
            ReportParameterInput[] CascadeInputs(string area,string child,string? region=null)
            {
                var inputs=new List<ReportParameterInput>{new(childParameter.Id,new("value",new[]{child})),new(areaParameter.Id,new("value",new[]{area}))};
                if(region!=null)inputs.Add(new(regionParameter.Id,new("value",new[]{region})));
                return inputs.ToArray();
            }
            config["Report:EnableParameterCascades"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("غیرفعال","query",cascadeDesign.Guid,cascadeDocument,CascadeInputs("5","105")));
            config["Report:EnableParameterCascades"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("والد نامعتبر","query",cascadeDesign.Guid,cascadeDocument,CascadeInputs("5","105","2")));
            var cascadeProfile=await profiles.Create("پارامترهای وابسته","query",cascadeDesign.Guid,cascadeDocument,CascadeInputs("5","105"));
            config["Report:EnableParameterQueryLookups"]="true";
            var queryParent=regionParameter with{ValueSource="query",TableSource=null,QuerySource=queryLabelled};
            var mixedDocument=new ReportParameterDocument(1,new[]{childParameter,areaParameter,queryParent});
            var mixedProfile=await profiles.Create("والد کوئری","query",cascadeDesign.Guid,mixedDocument,CascadeInputs("5","105"));
            Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(mixedProfile.Guid,CascadeInputs("5","105"))).Rows)));
            Assert.Equal("105",Assert.Single((await profiles.SavedOptions(mixedProfile.Guid,childParameter.Id,1,
                inputs:new[]{new ReportParameterInput(areaParameter.Id,new("value",new[]{"5"}))})).Options).Value);
            config["Report:EnableParameterQueryLookups"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(mixedProfile.Guid,childParameter.Id,1,
                inputs:new[]{new ReportParameterInput(areaParameter.Id,new("value",new[]{"5"}))}));
            // Mixed graph: table region -> bound query area -> table child.
            var areaLookupQuery=await store.Create(new(1,catalog.GUID,"ناحیه وابسته",
                "SELECT NumberValue FROM dbo.LabLookupOptions WHERE ParentValue = @parent",
                new[]{new CustomQueryParameter("@parent","والد","integer",true,"user")}));
            var boundArea=areaParameter with{ValueSource="query",TableSource=null,Dependencies=null,
                QuerySource=new(areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,1,"integer"),
                QueryBindings=new[]{new ReportParameterQueryBinding(regionParameter.Id,"@PARENT")}};
            var boundDocument=new ReportParameterDocument(1,new[]{childParameter,boundArea,regionParameter});
            config["Report:EnableParameterQueryLookups"]="true";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("غیرفعال","query",cascadeDesign.Guid,boundDocument,CascadeInputs("5","105")));
            config["Report:EnableParameterQueryInputBindings"]="true";
            Assert.True((await profiles.Validate("query",cascadeDesign.Guid,boundDocument,CascadeInputs("5","105"))).Valid);
            var boundProfile=await profiles.Create("وابستگی ترکیبی","query",cascadeDesign.Guid,boundDocument,CascadeInputs("5","105"));
            var openedBound=await profiles.Open(boundProfile.Guid);
            Assert.Equal(boundArea.QueryBindings!.ToArray(),openedBound.Document.Parameters.Single(p=>p.Id==boundArea.Id).QueryBindings!.ToArray());
            Assert.Equal(boundArea.QuerySource,openedBound.Document.Parameters.Single(p=>p.Id==boundArea.Id).QuerySource);
            Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(boundProfile.Guid,CascadeInputs("5","105"))).Rows)));
            Assert.Equal("100",Assert.Single(Assert.Single((await profiles.Preview(boundProfile.Guid,CascadeInputs("6","100","2"))).Rows)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(boundProfile.Guid,CascadeInputs("5","105","2")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(boundProfile.Guid,CascadeInputs("900","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1));
            var boundEmptyContext=Array.Empty<ReportParameterInput>();
            ReportParameterInput[] BoundRegion(string value)=>new[]{new ReportParameterInput(regionParameter.Id,new("value",new[]{value}))};
            var boundAreaPage=await profiles.DependentOptions("query",cascadeDesign.Guid,boundDocument,boundArea.Id,boundEmptyContext,1);
            Assert.Equal(new[]{"2","5"},boundAreaPage.Options.Select(o=>o.Value));Assert.False(boundAreaPage.HasMore);
            var savedBoundAreaPage=await profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,inputs:boundEmptyContext);
            Assert.Equal(boundAreaPage.Options.ToArray(),savedBoundAreaPage.Options.ToArray());
            Assert.Equal("6",Assert.Single((await profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,inputs:BoundRegion("2"))).Options).Value);
            Assert.Equal("5",Assert.Single((await profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,search:"5",inputs:boundEmptyContext)).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,inputs:BoundRegion("900")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,inputs:CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea,regionParameter with{Default=null}}),boundArea.Id,boundEmptyContext,1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea with{QueryBindings=new[]{new ReportParameterQueryBinding(regionParameter.Id,"@unknown")}},regionParameter}),boundArea.Id,boundEmptyContext,1));
            // Query-only edges do not require table cascade support.
            config["Report:EnableParameterCascades"]="false";
            Assert.Equal("6",Assert.Single((await profiles.SavedOptions(boundProfile.Guid,boundArea.Id,1,inputs:BoundRegion("2"))).Options).Value);
            config["Report:EnableParameterTableLookups"]="false";
            var freeRegion=regionParameter with{ValueSource="free",TableSource=null,Presentation=regionParameter.Presentation with{Control="number"}};
            Assert.Equal("6",Assert.Single((await profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea,freeRegion}),boundArea.Id,BoundRegion("2"),1)).Options).Value);
            config["Report:EnableParameterTableLookups"]="true";
            config["Report:EnableParameterCascades"]="true";
            var boundDeclarations=await profiles.QuerySourceInputs("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid);
            Assert.False(boundDeclarations.MetadataVerified);Assert.False(boundDeclarations.ExecutionAllowed);
            Assert.Equal(new QueryLookupInputDeclaration("@parent","والد","integer",true),Assert.Single(boundDeclarations.Inputs));
            var boundMetadata=await profiles.BoundQuerySourceColumns("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,
                new[]{new QueryLookupInput("@parent","integer","1")});
            Assert.True(boundMetadata.MetadataVerified);Assert.Equal(56,Assert.Single(boundMetadata.Columns).SqlType);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.BoundQuerySourceColumns("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,
                new[]{new QueryLookupInput("@parent","integer",null)}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.QuerySourceInputs("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,Guid.NewGuid()));

            // An existing table-child options endpoint also verifies its bound query ancestor.
            Assert.Equal("105",Assert.Single((await profiles.SavedOptions(boundProfile.Guid,childParameter.Id,1,
                inputs:new[]{new ReportParameterInput(boundArea.Id,new("value",new[]{"5"}))})).Options).Value);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(boundProfile.Guid,childParameter.Id,1,
                inputs:new[]{new ReportParameterInput(boundArea.Id,new("value",new[]{"5"})),new ReportParameterInput(regionParameter.Id,new("value",new[]{"2"}))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("ورودی نامعتبر","query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea with{QueryBindings=new[]{new ReportParameterQueryBinding(regionParameter.Id,"@unknown")}},regionParameter}),CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("بدون ورودی","query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea with{QueryBindings=null},regionParameter}),CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("نسخه نامعتبر","query",cascadeDesign.Guid,
                new(1,new[]{childParameter,boundArea with{QuerySource=boundArea.QuerySource! with{RevisionGuid=Guid.NewGuid()}},regionParameter}),CascadeInputs("5","105")));
            parentGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(boundProfile.Guid,CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(boundProfile.Guid,childParameter.Id,1,
                inputs:new[]{new ReportParameterInput(boundArea.Id,new("value",new[]{"5"}))}));
            parentGrant.IsDelete=false;await db.SaveChangesAsync();
            config["Report:EnableParameterQueryInputBindings"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(boundProfile.Guid,CascadeInputs("5","105")));
            config["Report:EnableParameterQueryLookups"]="false";
            var openedCascade=await profiles.Open(cascadeProfile.Guid);
            Assert.Equal(childParameter.Dependencies!.ToArray(),openedCascade.Document.Parameters[0].Dependencies!.ToArray());
            Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","105"))).Rows)));
            Assert.Equal("100",Assert.Single(Assert.Single((await profiles.Preview(cascadeProfile.Guid,CascadeInputs("6","100","2"))).Rows)));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","105","2")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","100")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","900")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1));
            Assert.Equal("1",(await profiles.SavedOptions(cascadeProfile.Guid,regionParameter.Id,1)).Options[0].Value);

            // Partial option context must not require the unrelated required child or execute the report.
            ReportParameterInput[] ParentInputs(string area,string? region=null)
            {
                var inputs=new List<ReportParameterInput>{new(areaParameter.Id,new("value",new[]{area}))};
                if(region!=null)inputs.Add(new(regionParameter.Id,new("value",new[]{region})));
                return inputs.ToArray();
            }
            var emptyContext=Array.Empty<ReportParameterInput>();
            var areaPage=await profiles.DependentOptions("query",cascadeDesign.Guid,cascadeDocument,areaParameter.Id,emptyContext,1);
            Assert.Equal(new[]{"2","5"},areaPage.Options.Select(o=>o.Value));
            var missingArea=await profiles.DependentOptions("query",cascadeDesign.Guid,cascadeDocument,childParameter.Id,emptyContext,1);
            Assert.Empty(missingArea.Options);Assert.False(missingArea.HasMore);
            var childPage=await profiles.DependentOptions("query",cascadeDesign.Guid,cascadeDocument,childParameter.Id,ParentInputs("5"),1,search:"نهایی");
            Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(childPage.Options));
            Assert.Equal("100",Assert.Single((await profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("6","2"))).Options).Value);
            Assert.Empty((await profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:emptyContext)).Options);
            Assert.Empty((await profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,search:"Alpha",inputs:ParentInputs("5"))).Options);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("5","2")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("900")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("5").Concat(ParentInputs("5")).ToArray()));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:new[]{
                new ReportParameterInput(areaParameter.Id,new("null",Array.Empty<string>()))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:new[]{
                new ReportParameterInput(Guid.NewGuid(),new("value",new[]{"5"}))}));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,regionParameter.Id,1,inputs:ParentInputs("5")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter,areaParameter,regionParameter with{Bindings=new[]{regionParameter.Bindings[0] with{RevisionGuid=Guid.NewGuid()}}}}),
                childParameter.Id,ParentInputs("5"),1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter,areaParameter,regionParameter with{Default=null,Dependencies=new[]{new ReportParameterDependency(childParameter.Id,parentField.GUID)}}}),
                childParameter.Id,ParentInputs("5"),1));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",cascadeDesign.Guid,
                new(1,new[]{childParameter with{Dependencies=new[]{new ReportParameterDependency(areaParameter.Id,projectId.GUID)}},areaParameter,regionParameter}),
                childParameter.Id,ParentInputs("5"),1));
            // Even though the selected child is valid, an ancestor whose lookup loses access must block the page.
            lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("5")));
            lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();

            parentGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","105")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:ParentInputs("5")));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.SavedOptions(cascadeProfile.Guid,childParameter.Id,1,inputs:emptyContext));
            await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.VerifyValues(catalog.GUID,labelledSource,Array.Empty<string>(),conditions:ChildConditions(null,"1")));
            parentGrant.IsDelete=false;await db.SaveChangesAsync();
            await lookup.VerifyValues(catalog.GUID,labelledSource,Array.Empty<string>(),conditions:ChildConditions(null,"1"));
            var optionalCascadeQuery=await store.Create(new(1,catalog.GUID,"وابسته اختیاری","SELECT Id FROM dbo.LabRows WHERE Id >= @region AND Id = @id",
                new[]{new CustomQueryParameter("@region","منطقه","integer",false,"user"),
                      new CustomQueryParameter("@id","شناسه","integer",false,"user")}));
            var optionalCascadeDesign=await designs.Create("طرح وابسته اختیاری",optionalCascadeQuery.QueryGuid,optionalCascadeQuery.RevisionGuid,new[]{1},
                new Dictionary<string,string?>{{"@region",null},{"@id",null}});
            var optionalCascadeTargets=await profiles.Targets("query",optionalCascadeDesign.Guid);
            var optionalParent=regionParameter with{Id=Guid.NewGuid(),Required=false,Default=null,
                Bindings=new[]{optionalCascadeTargets.Single(t=>t.Binding.SqlParameter=="@region").Binding}};
            var optionalChild=areaParameter with{Id=Guid.NewGuid(),Required=false,
                Bindings=new[]{optionalCascadeTargets.Single(t=>t.Binding.SqlParameter=="@id").Binding},
                Dependencies=new[]{new ReportParameterDependency(optionalParent.Id,parentField.GUID)}};
            config["Report:EnableParameterQueryLookups"]="true";
            config["Report:EnableParameterQueryInputBindings"]="true";
            var optionalBound=optionalChild with{ValueSource="query",TableSource=null,Dependencies=null,
                QuerySource=new(userOption.QueryGuid,userOption.RevisionGuid,1,"integer"),
                QueryBindings=new[]{new ReportParameterQueryBinding(optionalParent.Id,"@min")}};
            var optionalBoundProfile=await profiles.Create("کوئری وابسته اختیاری","query",optionalCascadeDesign.Guid,
                new(1,new[]{optionalBound,optionalParent}),null);
            Assert.Empty((await profiles.Preview(optionalBoundProfile.Guid,null)).Rows);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(optionalBoundProfile.Guid,
                new[]{new ReportParameterInput(optionalBound.Id,new("value",new[]{"5"}))}));
            Assert.Equal("5",Assert.Single(Assert.Single((await profiles.Preview(optionalBoundProfile.Guid,
                new[]{new ReportParameterInput(optionalParent.Id,new("value",new[]{"1"})),
                    new ReportParameterInput(optionalBound.Id,new("value",new[]{"5"}))})).Rows)));
            Assert.Empty((await profiles.SavedOptions(optionalBoundProfile.Guid,optionalBound.Id,1,inputs:boundEmptyContext)).Options);
            Assert.Equal("105",Assert.Single((await profiles.SavedOptions(optionalBoundProfile.Guid,optionalBound.Id,1,search:"105",
                inputs:new[]{new ReportParameterInput(optionalParent.Id,new("value",new[]{"1"}))})).Options).Value);
            // COUNT normally yields zero even when its predicate matches no rows. A missing parent must suppress it.
            var nullAggregate=await store.Create(new(1,catalog.GUID,"تعداد وابسته اختیاری",
                "SELECT COUNT(NumberValue) AS Total FROM dbo.LabLookupOptions WHERE NumberValue >= @min",
                new[]{new CustomQueryParameter("@min","حداقل","integer",false,"user")}));
            var aggregateBound=optionalBound with{QuerySource=new(nullAggregate.QueryGuid,nullAggregate.RevisionGuid,1,"integer")};
            var aggregateDocument=new ReportParameterDocument(1,new[]{aggregateBound,optionalParent});
            Assert.Empty((await profiles.DependentOptions("query",optionalCascadeDesign.Guid,aggregateDocument,aggregateBound.Id,boundEmptyContext,1)).Options);
            lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.DependentOptions("query",optionalCascadeDesign.Guid,aggregateDocument,aggregateBound.Id,boundEmptyContext,1));
            lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();
            var requiredBound=optionalBound with{QuerySource=new(areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,1,"integer"),
                QueryBindings=new[]{new ReportParameterQueryBinding(optionalParent.Id,"@parent")}};
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Create("والد الزامی خالی","query",optionalCascadeDesign.Guid,
                new(1,new[]{requiredBound,optionalParent}),null));
            config["Report:EnableParameterQueryInputBindings"]="false";
            config["Report:EnableParameterQueryLookups"]="false";
            var optionalCascade=await profiles.Create("وابسته اختیاری","query",optionalCascadeDesign.Guid,new(1,new[]{optionalChild,optionalParent}),null);
            Assert.Empty((await profiles.Preview(optionalCascade.Guid,null)).Rows);
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(optionalCascade.Guid,
                new[]{new ReportParameterInput(optionalChild.Id,new("value",new[]{"5"}))}));
            Assert.Equal("5",Assert.Single(Assert.Single((await profiles.Preview(optionalCascade.Guid,
                new[]{new ReportParameterInput(optionalParent.Id,new("value",new[]{"1"})),
                      new ReportParameterInput(optionalChild.Id,new("value",new[]{"5"}))})).Rows)));
            parentGrant.IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(optionalCascade.Guid,null));
            parentGrant.IsDelete=false;await db.SaveChangesAsync();
            config["Report:EnableParameterCascades"]="false";
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(cascadeProfile.Guid,CascadeInputs("5","105")));
            Assert.Equal("12.34",Assert.Single(Assert.Single((await profiles.Preview(labelledProfile.Guid,null)).Rows)));





            await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabRows FROM "+principal);
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join));
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Preview(savedComposition.Guid,runtime));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(profile.Guid,null));
            await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(singleProfile.Guid,null));
            await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabRows TO "+principal);
            projectGrants[1].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join));
            await Assert.ThrowsAsync<ServiceExeption>(()=>composedDesigns.Read(savedComposition.Guid,runtime));
            projectGrants[1].IsDelete=false;await db.SaveChangesAsync();
            grants[1].IsDelete=true;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join));
            grants[1].IsDelete=false;await db.SaveChangesAsync();
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join with{Right=b with{RevisionGuid=count.RevisionGuid}}));
            config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
            await Assert.ThrowsAsync<ServiceExeption>(()=>composition.Preview(join));
            config["Report:DemoOrganizationGuid"]=org.ToString();
            using(var canceled=new CancellationTokenSource())
            {
                canceled.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>composition.Preview(join,canceled.Token));
            }

            // Actual HTTP route resolves the saved revision again, never accepts SQL from the caller.
            builder.Host.UseDefaultServiceProvider(o=>{o.ValidateOnBuild=false;o.ValidateScopes=true;});
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            builder.AddApplicationServices();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddScoped<ExternalService>();
            builder.Services.AddDbContext<ApplicationDbContext>(o=>o.UseSqlServer(admin.ConnectionString));
            builder.Services.AddScoped<IApplicationDbContext>(sp=>sp.GetRequiredService<ApplicationDbContext>());
            builder.Services.AddScoped<IDbConnection>(_=>new SqlConnection(admin.ConnectionString));
            builder.Services.AddScoped<DapperRepository>();
            builder.Services.AddScoped<ICustomQueryMetadataVerifier,CustomQueryMetadataVerifier>();
            builder.Services.AddScoped<CustomQueryMetadataService>();
            builder.Services.AddScoped<QueryReportDesignService>();
            builder.Services.AddScoped<ICustomQueryCompositionVerifier,CustomQueryMetadataVerifier>();
            builder.Services.AddScoped<CustomQueryCompositionService>();
            builder.Services.AddScoped<ComposedReportDesignService>();
            builder.Services.AddScoped<ReportParameterProfileService>();
            builder.Services.AddScoped<IReportParameterTableLookupVerifier,CustomQueryMetadataVerifier>();
            builder.Services.AddScoped<ReportParameterTableLookup>();
            builder.Services.AddScoped<IReportParameterQueryLookupVerifier,CustomQueryMetadataVerifier>();
            builder.Services.AddScoped<ReportParameterQueryLookup>();
            builder.Services.AddScoped<IndependentDatasetSourceResolver>();
            builder.Services.AddScoped<IndependentDatasetPreflight>();
            builder.Services.AddScoped<IndependentReportDesignStore>();
            builder.Services.AddScoped<IndependentReportLayoutStore>();
            builder.Services.AddScoped<IndependentReportLayoutRuntime>();
            builder.Services.AddScoped<IndependentReportPreviewService>();
            builder.Services.AddScoped<IndependentReportOptionsService>();
            builder.Services.AddSingleton(TimeProvider.System);
            builder.Services.AddSingleton<IndependentReportDraftRegistry>();
            builder.Services.AddScoped<IndependentReportDraftService>();
            if(printBrowser)
            {
                config["ReportExport:Pdf:BundleRoot"]=printBundle;
                config["ReportExport:Pdf:ChromiumSandbox"]=Environment.GetEnvironmentVariable("REPORT_PDF_SANDBOX")??"true";
                builder.Services.AddSingleton<IIndependentReportPdfRenderer,ChromiumReportPdfRenderer>();
                builder.Services.AddSingleton<IIndependentPrintFontRegistry,BundledPrintFontRegistry>();
                builder.Services.AddSingleton<IPrintFontSanitizer,OtsPrintFontSanitizer>();
                builder.Services.AddSingleton<ICustomPrintFontStorage,PrivateCustomPrintFontStorage>();
                builder.Services.AddScoped<CustomPrintFontService>();
                builder.Services.AddScoped<IndependentReportFontPdfService>();
            }
            browserExports?.Register(builder,options);
            if(live)builder.Services.AddCors(o=>o.AddPolicy("Rpt34BindingBrowser",p=>p.WithOrigins("http://localhost:9876","http://127.0.0.1:9876").AllowAnyHeader().AllowAnyMethod()));
            await using(var app=builder.Build())
            {
                if(live)app.UseCors("Rpt34BindingBrowser");
                browserExports?.Map(app,options);
                new global::Web.Endpoints.Report().Map(app);
                await app.StartAsync();
                using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(35)};
                http.DefaultRequestHeaders.Add("Authorization","Bearer report-local-demo:demo-admin");
                http.DefaultRequestHeaders.Add("UserRole","101");
                const string root="/Report/Report/Designer/CustomQueries";
                var command=new CustomQueryPreviewCommand(count.QueryGuid,count.RevisionGuid,new Dictionary<string,string?>());
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanPreview);
                const string composedRoot="/Report/Report/Designer/ComposedReports";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanCompose);
                async Task<T> Post<T>(string route,object body)
                {
                    using var response=await http.PostAsJsonAsync(composedRoot+route,body);
                    response.EnsureSuccessStatusCode();Assert.True(response.Headers.CacheControl!.NoStore);
                    return (await response.Content.ReadFromJsonAsync<T>())!;
                }
                var tableDescription=await Post<CompositionSourceDescription>("/Inspect",new CompositionInspectQuery(a));
                Assert.Equal(aId,tableDescription.InstanceGuid);Assert.True(tableDescription.MetadataVerified);
                Assert.Equal(new[]{"شناسه پروژه","عنوان پروژه"},tableDescription.Columns.Select(x=>x.Label));
                Assert.Equal(56,tableDescription.Columns[0].SqlType);
                var queryDescription=await Post<CompositionSourceDescription>("/Inspect",new CompositionInspectQuery(b));
                Assert.Equal(bId,queryDescription.InstanceGuid);
                Assert.Equal("امتیاز",queryDescription.Columns[1].Label);
                Assert.Equal("تعداد",queryDescription.Columns[2].Label);
                Assert.Equal(combined.Columns.ToArray(),await Post<CustomQueryVerifiedColumn[]>("/Verify",new CompositionVerifyQuery(join)));
                var sampleComposition=await Post<CompositionPreviewResult>("/Preview",new CompositionSampleQuery(join));
                Assert.True(sampleComposition.HasMore);Assert.Equal(100,sampleComposition.Rows.Count);
                var apiComposition=await Post<ComposedReportDesignDto>("",new ComposedCreateCommand("طرح ترکیبی API",definition,runtime));
                Assert.False(apiComposition.RuntimeAvailable);
                var composedPage=await Post<ComposedDesignPage>("/List",new ComposedListQuery(1));
                Assert.Equal(3,composedPage.Items.Count);Assert.Contains(composedPage.Items,x=>x.Guid==apiComposition.Guid);
                var opened=await Post<ComposedDesignOpen>("/Open",new ComposedOpenQuery(apiComposition.Guid));
                Assert.False(opened.MetadataVerified);
                Assert.Equal(first.RevisionGuid,opened.Definition.Right.RevisionGuid);
                Assert.Equal(join.Projection.ToArray(),opened.Definition.Projection.ToArray());
                var readComposition=await Post<ComposedReportDesignDto>("/Read",new ComposedReadQuery(apiComposition.Guid,runtime));
                Assert.Equal(apiComposition.Guid,readComposition.Guid);
                var savedSample=await Post<ComposedReportDesignPreview>("/SavedPreview",new ComposedPreviewQuery(apiComposition.Guid,runtime));
                Assert.Equal(100,savedSample.Rows.Count);Assert.True(savedSample.HasMore);
                Assert.All(savedSample.Rows,r=>Assert.Equal(3,r.Count));
                using(var bad=await http.PostAsJsonAsync(composedRoot+"/Inspect",new CompositionInspectQuery(b with{RevisionGuid=count.RevisionGuid})))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                using(var bad=await http.PostAsJsonAsync(composedRoot+"/Inspect",new CompositionInspectQuery(a with{FieldGuids=new[]{Guid.NewGuid()}})))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableComposedReportDesigns"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanCompose);
                using(var disabled=await http.PostAsJsonAsync(composedRoot+"/Preview",new CompositionSampleQuery(join)))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableComposedReportDesigns"]="true";
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                Assert.Empty((await Post<ComposedDesignPage>("/List",new ComposedListQuery(1))).Items);
                using(var denied=await http.PostAsJsonAsync(composedRoot+"/Open",new ComposedOpenQuery(apiComposition.Guid)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(composedRoot+"/SavedPreview",new ComposedPreviewQuery(apiComposition.Guid,runtime)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();
                await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabProjects FROM "+principal);
                using(var denied=await http.PostAsJsonAsync(composedRoot+"/Inspect",new CompositionInspectQuery(a)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(composedRoot+"/SavedPreview",new ComposedPreviewQuery(apiComposition.Guid,runtime)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabProjects TO "+principal);

                const string designRoot="/Report/Report/Designer/QueryReports";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanDesign);
                var createDesign=new QueryReportDesignCreateCommand("طرح API",first.QueryGuid,first.RevisionGuid,new[]{3,2},values);
                QueryReportDesignDto apiDesign;
                using(var create=await http.PostAsJsonAsync(designRoot,createDesign))
                {
                    create.EnsureSuccessStatusCode();Assert.True(create.Headers.CacheControl!.NoStore);
                    apiDesign=(await create.Content.ReadFromJsonAsync<QueryReportDesignDto>())!;
                    Assert.Equal(first.RevisionGuid,apiDesign.RevisionGuid);
                    Assert.Equal(new[]{3,2},apiDesign.SelectedOrdinals);
                    Assert.False(apiDesign.RuntimeAvailable);
                }
                var listCommand=new QueryReportDesignListQuery(first.QueryGuid,first.RevisionGuid,1);
                using(var list=await http.PostAsJsonAsync(designRoot+"/List",listCommand))
                {
                    list.EnsureSuccessStatusCode();Assert.True(list.Headers.CacheControl!.NoStore);
                    var page=(await list.Content.ReadFromJsonAsync<QueryReportDesignPage>())!;
                    Assert.Equal(2,page.Items.Count);Assert.Contains(page.Items,x=>x.Guid==apiDesign.Guid);
                }
                using(var empty=await http.PostAsJsonAsync(designRoot+"/List",listCommand with{RevisionGuid=second.RevisionGuid}))
                {
                    empty.EnsureSuccessStatusCode();
                    Assert.Empty((await empty.Content.ReadFromJsonAsync<QueryReportDesignPage>())!.Items);
                }
                using(var wrong=await http.PostAsJsonAsync(designRoot+"/List",listCommand with{RevisionGuid=count.RevisionGuid}))
                    Assert.Equal(HttpStatusCode.BadRequest,wrong.StatusCode);
                using(var invalid=await http.PostAsJsonAsync(designRoot,createDesign with{SelectedOrdinals=new[]{2,2}}))
                    Assert.Equal(HttpStatusCode.BadRequest,invalid.StatusCode);
                using(var read=await http.PostAsJsonAsync(designRoot+"/Read",new QueryReportDesignReadQuery(apiDesign.Guid,values)))
                {
                    read.EnsureSuccessStatusCode();
                    var loaded=(await read.Content.ReadFromJsonAsync<QueryReportDesignDto>())!;
                    Assert.Equal("امتیاز",loaded.Columns[1].Label);
                    Assert.Equal(first.RevisionGuid,loaded.RevisionGuid);
                }
                var previewDesign=new QueryReportDesignPreviewQuery(apiDesign.Guid,values);
                using(var sample=await http.PostAsJsonAsync(designRoot+"/Preview",previewDesign))
                {
                    sample.EnsureSuccessStatusCode();
                    var projected=(await sample.Content.ReadFromJsonAsync<QueryReportDesignPreview>())!;
                    Assert.Equal(100,projected.Rows.Count);Assert.True(projected.HasMore);
                    Assert.All(projected.Rows,r=>Assert.Equal(new string?[]{"1","12.34"},r));
                }
                const string profileRoot="/Report/Report/Designer/ParameterProfiles";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseTableOptions);
                using(var optionsResponse=await http.PostAsJsonAsync(profileRoot+"/Options",new ParameterProfileOptionsQuery("query",integerDesign.Guid,numberSource,3)))
                {
                    optionsResponse.EnsureSuccessStatusCode();Assert.True(optionsResponse.Headers.CacheControl!.NoStore);
                    var page=await optionsResponse.Content.ReadFromJsonAsync<ReportParameterLookupPage>();
                    Assert.Equal(new[]{"101","102","103","104","105"},page!.Options.Select(o=>o.Value));
                }
                using(var optionsResponse=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(dynamicProfile.Guid,dynamicParameter.Id,2)))
                {
                    optionsResponse.EnsureSuccessStatusCode();Assert.True(optionsResponse.Headers.CacheControl!.NoStore);
                    var page=await optionsResponse.Content.ReadFromJsonAsync<ReportParameterLookupPage>();
                    Assert.Equal("51",page!.Options[0].Value);
                }
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(dynamicProfile.Guid,Guid.NewGuid())))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(dynamicProfile.Guid,
                    new[]{new ReportParameterInput(dynamicParameter.Id,new("value",new[]{"900"}))})))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableParameterTableLookups"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseTableOptions);
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(dynamicProfile.Guid,dynamicParameter.Id)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:EnableParameterTableLookups"]="true";

                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanManageParameters);
                async Task<T> ProfilePost<T>(string route,object body)
                {
                    using var response=await http.PostAsJsonAsync(profileRoot+route,body);
                    response.EnsureSuccessStatusCode();Assert.True(response.Headers.CacheControl!.NoStore);
                    return (await response.Content.ReadFromJsonAsync<T>())!;
                }
                config["Report:EnableParameterCascades"]="true";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseParameterCascades);
                var draftOptionRequest=new ParameterProfileDependentOptionsQuery("query",cascadeDesign.Guid,cascadeDocument,childParameter.Id,ParentInputs("5"),1,"نهایی");
                var beforeOptionCount=await db.ReportParameterProfile.CountAsync();
                var draftOptions=await ProfilePost<ReportParameterLookupPage>("/DependentOptions",draftOptionRequest);
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(draftOptions.Options));
                Assert.Equal(beforeOptionCount,await db.ReportParameterProfile.CountAsync());
                var savedDependentRequest=new ParameterProfileSavedOptionsQuery(cascadeProfile.Guid,childParameter.Id,1,Inputs:ParentInputs("6","2"));
                var savedDependentOptions=await ProfilePost<ReportParameterLookupPage>("/SavedOptions",savedDependentRequest);
                Assert.Equal("100",Assert.Single(savedDependentOptions.Options).Value);
                Assert.Empty((await ProfilePost<ReportParameterLookupPage>("/DependentOptions",draftOptionRequest with{Inputs=emptyContext})).Options);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/DependentOptions",draftOptionRequest with{Inputs=ParentInputs("5","2")}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",savedDependentRequest with{Inputs=null}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableParameterCascades"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseParameterCascades);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/DependentOptions",draftOptionRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",savedDependentRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableParameterCascades"]="true";
                config["Report:EnableParameterQueryLookups"]="true";
                config["Report:EnableParameterQueryInputBindings"]="true";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseQueryInputBindings);
                var boundDeclarationRequest=new ParameterProfileQuerySourceInputsQuery("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid);
                var declarations=await ProfilePost<QueryLookupInputCatalog>("/QuerySourceInputs",boundDeclarationRequest);
                Assert.Equal("@parent",Assert.Single(declarations.Inputs).Name);
                var boundColumnRequest=new ParameterProfileBoundQuerySourceColumnsQuery("query",cascadeDesign.Guid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,
                    new[]{new QueryLookupInput("@parent","integer","1")});
                Assert.True((await ProfilePost<CustomQueryVerifiedMetadata>("/BoundQuerySourceColumns",boundColumnRequest)).MetadataVerified);
                var boundOptionRequest=new ParameterProfileDependentOptionsQuery("query",cascadeDesign.Guid,boundDocument,boundArea.Id,BoundRegion("2"),1,"6");
                Assert.Equal("6",Assert.Single((await ProfilePost<ReportParameterLookupPage>("/DependentOptions",boundOptionRequest)).Options).Value);
                Assert.Equal("6",Assert.Single((await ProfilePost<ReportParameterLookupPage>("/SavedOptions",
                    new ParameterProfileSavedOptionsQuery(boundProfile.Guid,boundArea.Id,1,"6",BoundRegion("2")))).Options).Value);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/BoundQuerySourceColumns",boundColumnRequest with{SampleInputs=new[]{new QueryLookupInput("@parent","text","1")}}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/DependentOptions",boundOptionRequest with{Inputs=BoundRegion("900")}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableParameterQueryInputBindings"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseQueryInputBindings);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/DependentOptions",boundOptionRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/QuerySourceInputs",boundDeclarationRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableParameterQueryInputBindings"]="true";
                var boundSample=await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(boundProfile.Guid,CascadeInputs("5","105")));
                Assert.Equal("105",Assert.Single(Assert.Single(boundSample.Rows)));
                using(var badBound=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(boundProfile.Guid,CascadeInputs("5","105","2"))))
                    Assert.Equal(HttpStatusCode.BadRequest,badBound.StatusCode);
                using(var badBoundOptions=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(boundProfile.Guid,boundArea.Id,1)))
                    Assert.Equal(HttpStatusCode.BadRequest,badBoundOptions.StatusCode);
                if(live&&!extended)
                {
                    // Keep the original runner contract and readiness point unchanged.
                    await HoldBrowser(new{baseUrl=app.Urls.Single(),catalogGuid=catalog.GUID,
                        designGuid=cascadeDesign.Guid,profileGuid=boundProfile.Guid,queryGuid=areaLookupQuery.QueryGuid,
                        revisionGuid=areaLookupQuery.RevisionGuid,regionId=regionParameter.Id,areaId=boundArea.Id,childId=childParameter.Id});
                }
                config["Report:EnableParameterQueryInputBindings"]="false";
                config["Report:EnableParameterQueryLookups"]="false";
                var cascadeSample=await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(cascadeProfile.Guid,CascadeInputs("5","105")));
                Assert.Equal("105",Assert.Single(Assert.Single(cascadeSample.Rows)));
                using(var badCascade=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(cascadeProfile.Guid,CascadeInputs("5","105","2"))))
                    Assert.Equal(HttpStatusCode.BadRequest,badCascade.StatusCode);
                using(var unscoped=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(cascadeProfile.Guid,childParameter.Id,1)))
                    Assert.Equal(HttpStatusCode.BadRequest,unscoped.StatusCode);
                config["Report:EnableParameterCascades"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseQueryOptions);
                config["Report:EnableParameterQueryLookups"]="true";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseQueryOptions);
                var querySourceRequest=new ParameterProfileQuerySourceColumnsQuery("query",integerDesign.Guid,optionQuery.QueryGuid,optionQuery.RevisionGuid);
                var verifiedColumns=await ProfilePost<CustomQueryVerifiedMetadata>("/QuerySourceColumns",querySourceRequest);
                Assert.Equal(optionQuery.RevisionGuid,verifiedColumns.RevisionGuid);
                Assert.True(verifiedColumns.MetadataVerified);
                var queryOptionRequest=new ParameterProfileQueryOptionsQuery("query",integerDesign.Guid,queryLabelled,1,"%");
                Assert.Equal(new ReportParameterOption("2","پروژه 100% [A]"),
                    Assert.Single((await ProfilePost<ReportParameterLookupPage>("/QueryOptions",queryOptionRequest)).Options));
                Assert.Equal("105",Assert.Single((await ProfilePost<ReportParameterLookupPage>("/SavedOptions",
                    new ParameterProfileSavedOptionsQuery(queryProfile.Guid,queryParameter.Id,1,"نهایی"))).Options).Value);
                Assert.Equal("12.34",Assert.Single(Assert.Single((await ProfilePost<ReportParameterProfilePreview>("/Preview",
                    new ParameterProfilePreviewQuery(queryProfile.Guid,null))).Rows)));
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/QueryOptions",queryOptionRequest with{Source=queryLabelled with{RevisionGuid=Guid.NewGuid()}}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableParameterQueryLookups"]="false";
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(queryProfile.Guid,queryParameter.Id)))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                var searchedOptions=await ProfilePost<ReportParameterLookupPage>("/Options",new ParameterProfileOptionsQuery("query",integerDesign.Guid,labelledSource,1,"%"));
                Assert.Equal(new ReportParameterOption("2","پروژه 100% [A]"),Assert.Single(searchedOptions.Options));
                var savedSearch=await ProfilePost<ReportParameterLookupPage>("/SavedOptions",new ParameterProfileSavedOptionsQuery(labelledProfile.Guid,labelledParameter.Id,1,"نهایی"));
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(savedSearch.Options));
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(labelledProfile.Guid,labelledParameter.Id,1,new string('x',129))))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                var compositionTargets=await ProfilePost<ReportParameterTargetCatalog>("/Targets",new ParameterProfileTargetsQuery("composition",savedTwo.Guid));
                Assert.Equal(savedTwo.Guid,compositionTargets.DesignGuid);Assert.False(compositionTargets.MetadataVerified);
                Assert.Equal(new[]{aId,bId},compositionTargets.Targets.Select(t=>t.Binding.DatasetGuid));
                Assert.All(compositionTargets.Targets,t=>{
                    Assert.Equal(first.RevisionGuid,t.Binding.RevisionGuid);Assert.Equal("حداقل",t.Label);
                    Assert.Equal("decimal",t.Type);Assert.True(t.Required);Assert.False(t.System);
                });
                Assert.StartsWith("منبع اول",compositionTargets.Targets[0].SourceLabel!);
                Assert.StartsWith("منبع دوم",compositionTargets.Targets[1].SourceLabel!);
                var validationCommand=new ParameterProfileValidateCommand("composition",savedTwo.Guid,parameterDocument,null);
                var existingProfiles=await db.ReportParameterProfile.CountAsync();
                var validProfile=await ProfilePost<ReportParameterProfileValidation>("/Validate",validationCommand);
                Assert.True(validProfile.Valid);Assert.True(validProfile.MetadataVerified);
                Assert.Equal(existingProfiles,await db.ReportParameterProfile.CountAsync());
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/Validate",validationCommand with{Document=invalidProfile}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/Validate",validationCommand with{SampleInputs=new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"invalid"}))}}))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                var createdProfile=await ProfilePost<ReportParameterProfileDto>("",new ParameterProfileCreateCommand("پروفایل API","composition",savedTwo.Guid,parameterDocument,
                    new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"99.12345678"}))}));
                Assert.False(createdProfile.MetadataVerified);Assert.Equal(savedTwo.Guid,createdProfile.DesignGuid);
                var profileList=await ProfilePost<ReportParameterProfilePage>("/List",new ParameterProfileListQuery("composition",savedTwo.Guid,1));
                Assert.Equal(2,profileList.Items.Count);Assert.Contains(profileList.Items,p=>p.Guid==createdProfile.Guid);
                var openedProfile=await ProfilePost<ReportParameterProfileDto>("/Open",new ParameterProfileOpenQuery(createdProfile.Guid));
                Assert.Equal("0.1",Assert.Single(openedProfile.Document.Parameters[0].Default!.Values));
                var persistedProfile=await db.ReportParameterProfile.AsNoTracking().SingleAsync(p=>p.GUID==createdProfile.Guid);
                Assert.DoesNotContain("99.12345678",persistedProfile.DocumentJson);
                var profileSample=await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(createdProfile.Guid,null));
                Assert.Equal(createdProfile.Guid,profileSample.ProfileGuid);Assert.True(profileSample.MetadataVerified);
                Assert.Equal(100,profileSample.Rows.Count);Assert.All(profileSample.Rows,r=>Assert.Equal(new string?[]{"12.34","12.34"},r));
                Assert.Empty((await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(createdProfile.Guid,
                    new[]{new ReportParameterInput(threshold.Id,new("value",new[]{"13"}))}))).Rows);

                var queryTargets=await ProfilePost<ReportParameterTargetCatalog>("/Targets",new ParameterProfileTargetsQuery("query",design.Guid));
                Assert.Equal(design.Guid,Assert.Single(queryTargets.Targets).Binding.DatasetGuid);
                Assert.True((await ProfilePost<ReportParameterProfileValidation>("/Validate",new ParameterProfileValidateCommand("query",design.Guid,singleDocument,null))).Valid);
                var singleProfileSample=await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(singleProfile.Guid,null));
                Assert.Equal(new[]{"تعداد","امتیاز"},singleProfileSample.Columns.Select(x=>x.Label));
                Assert.All(singleProfileSample.Rows,r=>Assert.Equal(new string?[]{"1","12.34"},r));
                using(var bad=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(singleProfile.Guid,
                    new[]{new ReportParameterInput(manualThreshold.Id,new("value",new[]{"999"}))})))
                    Assert.Equal(HttpStatusCode.BadRequest,bad.StatusCode);
                config["Report:EnableReportParameterProfiles"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanManageParameters);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/Open",new ParameterProfileOpenQuery(createdProfile.Guid)))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableReportParameterProfiles"]="true";
                config["Report:EnableComposedReportDesigns"]="false";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanManageParameters);
                using(var disabled=await http.PostAsJsonAsync(profileRoot+"/Targets",new ParameterProfileTargetsQuery("composition",savedTwo.Guid)))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableComposedReportDesigns"]="true";
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Open",new ParameterProfileOpenQuery(createdProfile.Guid)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(createdProfile.Guid,null)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");

                config["Report:EnableQueryReportDesigns"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanDesign);
                using(var disabled=await http.PostAsJsonAsync(designRoot+"/Preview",previewDesign))
                    Assert.Equal(HttpStatusCode.BadRequest,disabled.StatusCode);
                config["Report:EnableQueryReportDesigns"]="true";
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                using(var denied=await http.PostAsJsonAsync(designRoot+"/List",listCommand))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(designRoot+"/Read",new QueryReportDesignReadQuery(apiDesign.Guid,values)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();

                using(var response=await http.PostAsJsonAsync(root+"/Preview",command))
                {
                    response.EnsureSuccessStatusCode();Assert.True(response.Headers.CacheControl!.NoStore);
                    var result=await response.Content.ReadFromJsonAsync<CustomQueryPreviewResult>();
                    Assert.Equal(count.RevisionGuid,result!.RevisionGuid);
                    Assert.Equal("104",Assert.Single(Assert.Single(result.Rows)));
                }
                config["Report:EnableCustomQueryPreview"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanPreview);
                using(var denied=await http.PostAsJsonAsync(root+"/Preview",command))Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:EnableCustomQueryPreview"]="true";
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                using(var denied=await http.PostAsJsonAsync(root+"/Preview",command))Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();
                await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabRows FROM "+principal);
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(createdProfile.Guid,null)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Validate",validationCommand))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(designRoot+"/Preview",previewDesign))Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(root+"/Preview",command))Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                // Boolean option values use exact SQL bit, typed membership, and canonical searchable strings.
                config["Report:EnableParameterTableLookups"]="true";
                config["Report:EnableParameterQueryLookups"]="true";
                config["Report:EnableParameterCascades"]="true";
                await source.ExecuteAsync("""
                    ALTER TABLE dbo.LabLookupOptions ADD FlagValue bit NULL;
                    """);
                await source.ExecuteAsync("""
                    UPDATE dbo.LabLookupOptions SET FlagValue=CASE WHEN NumberValue IS NULL THEN NULL
                        WHEN OrgLocationGUID=@org AND IsDeleted=0 THEN 0 ELSE 1 END;
                    """,new{org});
                var flagField=new Field{TableGUID=lookupTable.GUID,EnName="FlagValue",Name="وضعیت",FieldType="bit",CreatedByIP="",LastModifiedByIP=""};
                var flagGrant=new Permission{FieldGuid=flagField.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""};
                db.Add(flagField);db.Add(flagGrant);await db.SaveChangesAsync();
                var flagSource=new ReportParameterTableSource(lookupTable.GUID,flagField.GUID,"boolean");
                Assert.Equal(new ReportParameterOption("false","false"),Assert.Single((await lookup.Options(catalog.GUID,flagSource)).Options));
                await lookup.RequireValue(catalog.GUID,flagSource,"0");
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,flagSource,"true"));
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource with{Type="boolean"}));
                var flagQuery=await store.Create(new(1,catalog.GUID,"گزینه وضعیت","SELECT FlagValue FROM dbo.LabLookupOptions",Array.Empty<CustomQueryParameter>()));
                var flagQuerySource=new ReportParameterQuerySource(flagQuery.QueryGuid,flagQuery.RevisionGuid,1,"boolean");
                Assert.Equal(new ReportParameterOption("false","false"),Assert.Single((await queryLookup.Options(catalog.GUID,flagQuerySource)).Options));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,flagQuerySource,new[]{"true"}));
                await source.ExecuteAsync("UPDATE dbo.LabLookupOptions SET FlagValue=1 WHERE NumberValue=105 AND OrgLocationGUID=@org AND IsDeleted=0",new{org});
                Assert.Equal(new[]{"false","true"},(await lookup.Options(catalog.GUID,flagSource)).Options.Select(o=>o.Value));
                Assert.Equal(new ReportParameterOption("true","true"),Assert.Single((await lookup.Options(catalog.GUID,flagSource,search:"true")).Options));
                Assert.Equal(new ReportParameterOption("false","false"),Assert.Single((await queryLookup.Options(catalog.GUID,flagQuerySource,search:"false")).Options));
                await lookup.RequireValue(catalog.GUID,flagSource,"1");
                await queryLookup.VerifyValues(catalog.GUID,flagQuerySource,new[]{"true","false"});
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,flagSource,"2"));
                var flagCondition=new[]{new ParameterCascadeCondition(flagField.GUID,"boolean","true")};
                Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,numberSource,conditions:flagCondition)).Options).Value);
                var flagTargetQuery=await store.Create(new(1,catalog.GUID,"گزارش وضعیت",
                    "SELECT FlagValue FROM dbo.LabLookupOptions WHERE FlagValue = @flag GROUP BY FlagValue",
                    new[]{new CustomQueryParameter("@flag","وضعیت","boolean",true,"user")}));
                var flagDesign=await designs.Create("طرح وضعیت",flagTargetQuery.QueryGuid,flagTargetQuery.RevisionGuid,new[]{1},
                    new Dictionary<string,string?>{{"@flag","true"}});
                var flagTarget=Assert.Single(await profiles.Targets("query",flagDesign.Guid));
                var flagParameter=new ReportParameterDefinition(Guid.NewGuid(),"flag","boolean","single",true,
                    new("وضعیت","select",0),"table",Array.Empty<ReportParameterOption>(),new("value",new[]{"true"}),new[]{flagTarget.Binding},flagSource);
                var flagProfile=await profiles.Create("پروفایل وضعیت","query",flagDesign.Guid,new(1,new[]{flagParameter}),null);
                Assert.Equal("true",Assert.Single(Assert.Single((await profiles.Preview(flagProfile.Guid,null)).Rows)));
                Assert.Equal("false",Assert.Single(Assert.Single((await profiles.Preview(flagProfile.Guid,
                    new[]{new ReportParameterInput(flagParameter.Id,new("value",new[]{"false"}))})).Rows)));
                var flagQueryParameter=flagParameter with{ValueSource="query",TableSource=null,QuerySource=flagQuerySource};
                var flagQueryProfile=await profiles.Create("پروفایل وضعیت کوئری","query",flagDesign.Guid,new(1,new[]{flagQueryParameter}),null);
                Assert.Equal("true",Assert.Single(Assert.Single((await profiles.Preview(flagQueryProfile.Guid,null)).Rows)));
                Assert.Equal(new[]{"false","true"},(await profiles.SavedOptions(flagQueryProfile.Guid,flagParameter.Id,1)).Options.Select(o=>o.Value));
                flagGrant.IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,flagSource));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,flagQuerySource));
                // Decimal lookup domain is verified from SQL metadata, not inferred from sample rows.
                await source.ExecuteAsync("ALTER TABLE dbo.LabLookupOptions ADD DecimalValue decimal(28,8) NULL, WideValue decimal(29,8) NULL, FineValue numeric(28,9) NULL;");
                await source.ExecuteAsync("""
                    UPDATE dbo.LabLookupOptions SET DecimalValue=CASE
                        WHEN NumberValue=105 AND OrgLocationGUID=@org AND IsDeleted=0 THEN 9007199254740993.00000001
                        WHEN NumberValue=1 AND OrgLocationGUID=@org AND IsDeleted=0 THEN -0.12500000
                        WHEN OrgLocationGUID<>@org OR IsDeleted=1 THEN 88.12345678 ELSE NULL END,
                        WideValue=1, FineValue=1;
                    """,new{org});
                var decimalFields=new[]{"DecimalValue","WideValue","FineValue"}.Select(n=>new Field{
                    TableGUID=lookupTable.GUID,EnName=n,Name="مقدار اعشاری",FieldType="decimal",CreatedByIP="",LastModifiedByIP=""}).ToArray();
                var decimalGrants=decimalFields.Select(field=>new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
                db.AddRange(decimalFields);db.AddRange(decimalGrants);await db.SaveChangesAsync();
                var decimalSource=new ReportParameterTableSource(lookupTable.GUID,decimalFields[0].GUID,"decimal");
                const string precise="9007199254740993.00000001";
                Assert.Equal(new[]{"-0.12500000",precise},(await lookup.Options(catalog.GUID,decimalSource)).Options.Select(o=>o.Value));
                Assert.Equal(precise,Assert.Single((await lookup.Options(catalog.GUID,decimalSource,search:"00000001")).Options).Value);
                await lookup.RequireValue(catalog.GUID,decimalSource,precise);
                await lookup.RequireValue(catalog.GUID,decimalSource,"-0.125");
                foreach(var invalidDecimal in new[]{"88.12345678","9007199254740993.00000002","9007199254740993.00000001000000000001"})
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,decimalSource,invalidDecimal));
                foreach(var unsupported in decimalFields.Skip(1))
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,decimalSource with{FieldGuid=unsupported.GUID}));
                var decimalQuery=await store.Create(new(1,catalog.GUID,"گزینه اعشاری","SELECT DecimalValue, WideValue, FineValue FROM dbo.LabLookupOptions",Array.Empty<CustomQueryParameter>()));
                var decimalQuerySource=new ReportParameterQuerySource(decimalQuery.QueryGuid,decimalQuery.RevisionGuid,1,"decimal");
                Assert.Equal((await lookup.Options(catalog.GUID,decimalSource)).Options.ToArray(),(await queryLookup.Options(catalog.GUID,decimalQuerySource)).Options.ToArray());
                await queryLookup.VerifyValues(catalog.GUID,decimalQuerySource,new[]{precise,"-0.125"});
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,decimalQuerySource,new[]{"88.12345678"}));
                foreach(var ordinal in new[]{2,3})
                    await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,decimalQuerySource with{ValueOrdinal=ordinal}));
                Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(decimalFields[0].GUID,"decimal",precise)})).Options).Value);
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(decimalFields[1].GUID,"decimal",null)}));
                var decimalTargetQuery=await store.Create(new(1,catalog.GUID,"گزارش اعشاری",
                    "SELECT DecimalValue FROM dbo.LabLookupOptions WHERE DecimalValue = @amount GROUP BY DecimalValue",
                    new[]{new CustomQueryParameter("@amount","مقدار","decimal",true,"user")}));
                var decimalDesign=await designs.Create("طرح اعشاری",decimalTargetQuery.QueryGuid,decimalTargetQuery.RevisionGuid,new[]{1},
                    new Dictionary<string,string?>{{"@amount",precise}});
                var decimalTarget=Assert.Single(await profiles.Targets("query",decimalDesign.Guid));
                var decimalParameter=new ReportParameterDefinition(Guid.NewGuid(),"amount","decimal","single",true,
                    new("مقدار","select",0),"table",Array.Empty<ReportParameterOption>(),new("value",new[]{precise}),new[]{decimalTarget.Binding},decimalSource);
                var decimalProfile=await profiles.Create("پروفایل اعشاری","query",decimalDesign.Guid,new(1,new[]{decimalParameter}),null);
                Assert.Equal(precise,Assert.Single(Assert.Single((await profiles.Preview(decimalProfile.Guid,null)).Rows)));
                var decimalQueryParameter=decimalParameter with{ValueSource="query",TableSource=null,QuerySource=decimalQuerySource};
                var decimalQueryProfile=await profiles.Create("پروفایل کوئری اعشاری","query",decimalDesign.Guid,new(1,new[]{decimalQueryParameter}),null);
                Assert.Equal("-0.12500000",Assert.Single(Assert.Single((await profiles.Preview(decimalQueryProfile.Guid,
                    new[]{new ReportParameterInput(decimalParameter.Id,new("value",new[]{"-0.125"}))})).Rows)));
                decimalGrants[0].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,decimalSource));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,decimalQuerySource));
                // Exact wall-clock timestamps: no timezone conversion or millisecond rounding.
                await source.ExecuteAsync("ALTER TABLE dbo.LabLookupOptions ADD InstantValue datetime2(7) NULL, LegacyInstant datetime NULL, OffsetInstant datetimeoffset(7) NULL;");
                await source.ExecuteAsync("""
                    UPDATE dbo.LabLookupOptions SET InstantValue=CASE
                        WHEN NumberValue=105 AND OrgLocationGUID=@org AND IsDeleted=0 THEN CONVERT(datetime2(7),'2026-03-21T23:59:59.1234567',126)
                        WHEN NumberValue=1 AND OrgLocationGUID=@org AND IsDeleted=0 THEN CONVERT(datetime2(7),'2026-03-21T00:00:00',126)
                        WHEN OrgLocationGUID<>@org OR IsDeleted=1 THEN CONVERT(datetime2(7),'2026-03-22T00:00:00',126) ELSE NULL END,
                        LegacyInstant='2026-03-21T00:00:00',OffsetInstant='2026-03-21T00:00:00+03:30';
                    """,new{org});
                var instantFields=new[]{"InstantValue","LegacyInstant","OffsetInstant"}.Select(n=>new Field{
                    TableGUID=lookupTable.GUID,EnName=n,Name="زمان",FieldType="datetime",CreatedByIP="",LastModifiedByIP=""}).ToArray();
                var instantGrants=instantFields.Select(field=>new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
                db.AddRange(instantFields);db.AddRange(instantGrants);await db.SaveChangesAsync();
                var instantSource=new ReportParameterTableSource(lookupTable.GUID,instantFields[0].GUID,"datetime");
                const string midnight="2026-03-21T00:00:00.0000000",preciseInstant="2026-03-21T23:59:59.1234567";
                Assert.Equal(new[]{midnight,preciseInstant},(await lookup.Options(catalog.GUID,instantSource)).Options.Select(o=>o.Value));
                Assert.Equal(new ReportParameterOption(preciseInstant,preciseInstant),
                    Assert.Single((await lookup.Options(catalog.GUID,instantSource,search:"1234567")).Options));
                Assert.Equal(midnight,Assert.Single((await lookup.Options(catalog.GUID,instantSource,search:".0000000")).Options).Value);
                await lookup.RequireValue(catalog.GUID,instantSource,preciseInstant);
                await lookup.RequireValue(catalog.GUID,instantSource,"2026-03-21T00:00:00");
                foreach(var invalidInstant in new[]{"2026-03-22T00:00:00","2026-03-21T23:59:59.1234568","2026-03-21T23:59:59.12345678","2026-03-21T23:59:59Z","2026-03-21T23:59:59+03:30"})
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,instantSource,invalidInstant));
                foreach(var unsupported in instantFields.Skip(1))
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,instantSource with{FieldGuid=unsupported.GUID}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,instantSource with{Type="date"}));
                var instantQuery=await store.Create(new(1,catalog.GUID,"گزینه زمان","SELECT InstantValue, LegacyInstant FROM dbo.LabLookupOptions",Array.Empty<CustomQueryParameter>()));
                var instantQuerySource=new ReportParameterQuerySource(instantQuery.QueryGuid,instantQuery.RevisionGuid,1,"datetime");
                Assert.Equal((await lookup.Options(catalog.GUID,instantSource)).Options.ToArray(),(await queryLookup.Options(catalog.GUID,instantQuerySource)).Options.ToArray());
                await queryLookup.VerifyValues(catalog.GUID,instantQuerySource,new[]{preciseInstant,midnight});
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,instantQuerySource,new[]{"2026-03-21T23:59:59.1234568"}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,instantQuerySource with{ValueOrdinal=2}));
                Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(instantFields[0].GUID,"datetime",preciseInstant)})).Options).Value);
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(instantFields[1].GUID,"datetime",null)}));
                var instantTargetQuery=await store.Create(new(1,catalog.GUID,"گزارش زمان",
                    "SELECT InstantValue FROM dbo.LabLookupOptions WHERE InstantValue = @instant GROUP BY InstantValue",
                    new[]{new CustomQueryParameter("@instant","زمان","datetime",true,"user")}));
                var instantDesign=await designs.Create("طرح زمان",instantTargetQuery.QueryGuid,instantTargetQuery.RevisionGuid,new[]{1},
                    new Dictionary<string,string?>{{"@instant",preciseInstant}});
                var instantTarget=Assert.Single(await profiles.Targets("query",instantDesign.Guid));
                var instantParameter=new ReportParameterDefinition(Guid.NewGuid(),"instant","datetime","single",true,
                    new("زمان","select",0),"table",Array.Empty<ReportParameterOption>(),new("value",new[]{preciseInstant}),new[]{instantTarget.Binding},instantSource);
                var instantProfile=await profiles.Create("پروفایل زمان","query",instantDesign.Guid,new(1,new[]{instantParameter}),null);
                Assert.Equal(preciseInstant,Assert.Single(Assert.Single((await profiles.Preview(instantProfile.Guid,null)).Rows)));
                var instantQueryParameter=instantParameter with{ValueSource="query",TableSource=null,QuerySource=instantQuerySource};
                var instantQueryProfile=await profiles.Create("پروفایل کوئری زمان","query",instantDesign.Guid,new(1,new[]{instantQueryParameter}),null);
                Assert.Equal(midnight,Assert.Single(Assert.Single((await profiles.Preview(instantQueryProfile.Guid,
                    new[]{new ReportParameterInput(instantParameter.Id,new("value",new[]{midnight}))})).Rows)));
                instantGrants[0].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,instantSource));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,instantQuerySource));
                // Text identities are exact even on a case/accent-insensitive source collation.
                await source.ExecuteAsync("ALTER TABLE dbo.LabLookupOptions ADD TextValue nvarchar(80) COLLATE Latin1_General_100_CI_AI NULL, AsciiValue varchar(80) NULL, FixedValue nchar(80) NULL, HugeValue nvarchar(max) NULL;");
                await source.ExecuteAsync("""
                    UPDATE dbo.LabLookupOptions SET TextValue=CASE
                        WHEN OrgLocationGUID<>@org OR IsDeleted=1 THEN N'محرمانه'
                        WHEN NumberValue=1 THEN N'Alpha'
                        WHEN NumberValue=2 THEN N'alpha'
                        WHEN NumberValue=3 THEN N'Alpha '
                        WHEN NumberValue=4 THEN N'Álpha'
                        WHEN NumberValue=5 THEN N''
                        WHEN NumberValue=6 THEN N'   '
                        WHEN NumberValue=105 THEN N'پروژه %_[A]' ELSE NULL END,
                        AsciiValue=CASE WHEN NumberValue=105 AND OrgLocationGUID=@org AND IsDeleted=0 THEN 'Code-105' ELSE NULL END,
                        FixedValue=N'fixed',HugeValue=N'long';
                    """,new{org});
                var textFields=new[]{"TextValue","AsciiValue","FixedValue","HugeValue"}.Select(n=>new Field{
                    TableGUID=lookupTable.GUID,EnName=n,Name="متن",FieldType="text",CreatedByIP="",LastModifiedByIP=""}).ToArray();
                var textGrants=textFields.Select(field=>new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
                db.AddRange(textFields);db.AddRange(textGrants);await db.SaveChangesAsync();
                var textSource=new ReportParameterTableSource(lookupTable.GUID,textFields[0].GUID,"text");
                var textValues=new[]{"Alpha","alpha","Alpha ","Álpha","پروژه %_[A]"};
                var textPage=await lookup.Options(catalog.GUID,textSource);
                Assert.False(textPage.HasMore);
                Assert.Equal(textValues.OrderBy(v=>v,StringComparer.Ordinal),textPage.Options.Select(o=>o.Value).OrderBy(v=>v,StringComparer.Ordinal));
                Assert.Equal(textPage.Options.Select(o=>o.Value),textPage.Options.Select(o=>o.Label));
                Assert.Equal(textPage.Options.ToArray(),(await lookup.Options(catalog.GUID,textSource)).Options.ToArray());
                Assert.Equal(new[]{"Alpha","Alpha "},(await lookup.Options(catalog.GUID,textSource,search:"Alpha")).Options.Select(o=>o.Value));
                Assert.Equal("پروژه %_[A]",Assert.Single((await lookup.Options(catalog.GUID,textSource,search:"%_[A]")).Options).Value);
                foreach(var value in textValues)await lookup.RequireValue(catalog.GUID,textSource,value);
                foreach(var rejected in new[]{"ALPHA","Alpha  ","","   ","محرمانه","پروژه %_[a]",new string('x',257)})
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,textSource,rejected));
                Assert.Equal("Code-105",Assert.Single((await lookup.Options(catalog.GUID,textSource with{FieldGuid=textFields[1].GUID})).Options).Value);
                foreach(var unsupported in textFields.Skip(2))
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,textSource with{FieldGuid=unsupported.GUID}));
                var textQuery=await store.Create(new(1,catalog.GUID,"گزینه متن","SELECT TextValue, AsciiValue, FixedValue, HugeValue FROM dbo.LabLookupOptions",Array.Empty<CustomQueryParameter>()));
                var textQuerySource=new ReportParameterQuerySource(textQuery.QueryGuid,textQuery.RevisionGuid,1,"text");
                Assert.Equal(textPage.Options.ToArray(),(await queryLookup.Options(catalog.GUID,textQuerySource)).Options.ToArray());
                await queryLookup.VerifyValues(catalog.GUID,textQuerySource,new[]{"Alpha ","پروژه %_[A]"});
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.VerifyValues(catalog.GUID,textQuerySource,new[]{"ALPHA"}));
                foreach(var ordinal in new[]{3,4})
                    await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,textQuerySource with{ValueOrdinal=ordinal}));
                Assert.Equal("1",Assert.Single((await lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(textFields[0].GUID,"text","Alpha")})).Options).Value);
                Assert.Equal("3",Assert.Single((await lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(textFields[0].GUID,"text","Alpha ")})).Options).Value);
                Assert.Empty((await lookup.Options(catalog.GUID,numberSource,
                    conditions:new[]{new ParameterCascadeCondition(textFields[0].GUID,"text","ALPHA")})).Options);
                var textTargetQuery=await store.Create(new(1,catalog.GUID,"گزارش متن",
                    "SELECT TextValue FROM dbo.LabLookupOptions WHERE TextValue = @textValue GROUP BY TextValue",
                    new[]{new CustomQueryParameter("@textValue","متن","text",true,"user")}));
                var textDesign=await designs.Create("طرح متن",textTargetQuery.QueryGuid,textTargetQuery.RevisionGuid,new[]{1},
                    new Dictionary<string,string?>{{"@textValue","پروژه %_[A]"}});
                var textTarget=Assert.Single(await profiles.Targets("query",textDesign.Guid));
                var textParameter=new ReportParameterDefinition(Guid.NewGuid(),"textValue","text","single",true,
                    new("متن","select",0),"table",Array.Empty<ReportParameterOption>(),new("value",new[]{"پروژه %_[A]"}),new[]{textTarget.Binding},textSource);
                var textProfile=await profiles.Create("پروفایل متن","query",textDesign.Guid,new(1,new[]{textParameter}),null);
                Assert.Equal("پروژه %_[A]",Assert.Single(Assert.Single((await profiles.Preview(textProfile.Guid,null)).Rows)));
                var textQueryParameter=textParameter with{ValueSource="query",TableSource=null,QuerySource=textQuerySource};
                var textQueryProfile=await profiles.Create("پروفایل کوئری متن","query",textDesign.Guid,new(1,new[]{textQueryParameter}),null);
                Assert.Equal("پروژه %_[A]",Assert.Single(Assert.Single((await profiles.Preview(textQueryProfile.Guid,null)).Rows)));
                await Assert.ThrowsAsync<ServiceExeption>(()=>profiles.Preview(textQueryProfile.Guid,
                    new[]{new ReportParameterInput(textParameter.Id,new("value",new[]{"ALPHA"}))}));
                textGrants[0].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,textSource));
                await Assert.ThrowsAsync<ServiceExeption>(()=>queryLookup.Options(catalog.GUID,textQuerySource));
                // View lookup is opt-in and only executes a proven, independently authorized base projection.
                await source.ExecuteAsync("CREATE VIEW dbo.LabLookupView WITH SCHEMABINDING AS SELECT NumberValue, LabelValue, ParentValue, OrgLocationGUID, IsDeleted FROM dbo.LabLookupOptions;");
                await source.ExecuteAsync("GRANT SELECT, VIEW DEFINITION ON OBJECT::dbo.LabLookupView TO "+principal);
                var viewTable=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="نمای گزینه‌ها",EnName="LabLookupView",Schema="dbo",KeyName="NumberValue",CreatedByIP="",LastModifiedByIP=""};
                var viewFields=new[]{"NumberValue","LabelValue","ParentValue"}.Select((n,i)=>new Field{
                    TableGUID=viewTable.GUID,EnName=n,Name="ستون "+i,FieldType=i==1?"text":"int",CreatedByIP="",LastModifiedByIP=""}).ToArray();
                var viewGrants=viewFields.Select(field=>new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
                db.Add(viewTable);db.AddRange(viewFields);db.AddRange(viewGrants);await db.SaveChangesAsync();
                // RPT-51G: a direct analytical report can be created from a proven projection
                // without authored SQL. The view and base grants and row scopes both remain mandatory.
                var viewAnalyticsFlag=config["Report:EnableIndependentDatasetDesigns"];
                var viewStreamFlag=config["Report:EnableIndependentStreaming"];
                QueryReportDesignDto? analyticsViewDesign=null;
                var emptyViewValues=new Dictionary<string,string?>();
                try
                {
                    config["Report:EnableIndependentDatasetDesigns"]="true";
                    using(var createdView=await http.PostAsJsonAsync(designRoot,new QueryReportDesignCreateCommand(
                        "گزارش نمای اطلاعاتی",Guid.Empty,Guid.Empty,Array.Empty<int>(),emptyViewValues,
                        new(catalog.GUID,viewTable.GUID,new[]{viewFields[0].GUID,viewFields[1].GUID}))))
                    {
                        createdView.EnsureSuccessStatusCode();
                        analyticsViewDesign=(await createdView.Content.ReadFromJsonAsync<QueryReportDesignDto>())!;
                        Assert.Equal(2,analyticsViewDesign.Columns.Count);
                    }
                    var analyticsVerifier=new CustomQueryMetadataVerifier(config,db:db,policy:policy);
                    var analyticsDraft=new CustomQueryDraft(1,catalog.GUID,"گزارش نما",
                        "SELECT NumberValue AS [value], LabelValue AS [label] FROM dbo.LabLookupView",
                        Array.Empty<CustomQueryParameter>(),Array.Empty<CustomQueryOutputLabel>());
                    var analyticsColumns=await analyticsVerifier.Verify(analyticsDraft,catalog.EnName,viewTable,viewFields,org,emptyViewValues,CancellationToken.None);
                    config["Report:EnableIndependentStreaming"]="true";
                    var streamedViewRows=new List<IReadOnlyList<string?>>();
                    await analyticsVerifier.StreamRows(analyticsDraft,catalog.EnName,viewTable,viewFields,org,emptyViewValues,
                        analyticsColumns,(row,_)=>{streamedViewRows.Add(row);return ValueTask.CompletedTask;},CancellationToken.None);
                    Assert.Contains(streamedViewRows,r=>r[0]=="105"&&r[1]=="پروژه نهایی");
                    Assert.DoesNotContain(streamedViewRows,r=>(r[0] is "900" or "901")||(r[1] is "محرمانه" or "Aardvark"));
                    var previewRequest=new QueryReportDesignPreviewQuery(analyticsViewDesign.Guid,emptyViewValues);
                    using(var previewView=await http.PostAsJsonAsync(designRoot+"/Preview",previewRequest))
                        previewView.EnsureSuccessStatusCode();
                    lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
                    try
                    {
                        using var deniedView=await http.PostAsJsonAsync(designRoot+"/Preview",previewRequest);
                        Assert.Equal(HttpStatusCode.BadRequest,deniedView.StatusCode);
                    }
                    finally{lookupGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                    viewGrants[0].IsDelete=true;await db.SaveChangesAsync();
                    try
                    {
                        using var deniedView=await http.PostAsJsonAsync(designRoot+"/Preview",previewRequest);
                        Assert.Equal(HttpStatusCode.BadRequest,deniedView.StatusCode);
                    }
                    finally{viewGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                    await source.ExecuteAsync("ALTER VIEW dbo.LabLookupView WITH SCHEMABINDING AS SELECT NumberValue, LabelValue, ParentValue, OrgLocationGUID, IsDeleted FROM dbo.LabLookupOptions WHERE NumberValue=105;");
                    try
                    {
                        using var deniedView=await http.PostAsJsonAsync(designRoot+"/Preview",previewRequest);
                        Assert.Equal(HttpStatusCode.BadRequest,deniedView.StatusCode);
                    }
                    finally
                    {
                        await source.ExecuteAsync("ALTER VIEW dbo.LabLookupView WITH SCHEMABINDING AS SELECT NumberValue, LabelValue, ParentValue, OrgLocationGUID, IsDeleted FROM dbo.LabLookupOptions;");
                    }
                }
                finally
                {
                    config["Report:EnableIndependentDatasetDesigns"]=viewAnalyticsFlag;
                    config["Report:EnableIndependentStreaming"]=viewStreamFlag;
                    if(analyticsViewDesign!=null)
                    {
                        await db.QueryReportDesign.Where(d=>d.GUID==analyticsViewDesign.Guid).ExecuteDeleteAsync();
                        await db.CustomQueryRevision.Where(r=>r.GUID==analyticsViewDesign.RevisionGuid).ExecuteDeleteAsync();
                        await db.CustomQuerySource.Where(q=>q.GUID==analyticsViewDesign.QueryGuid).ExecuteDeleteAsync();
                    }
                }
                var viewSource=new ReportParameterTableSource(viewTable.GUID,viewFields[0].GUID,"integer",viewFields[1].GUID);
                var viewCondition=new[]{new ParameterCascadeCondition(viewFields[2].GUID,"integer","5")};
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseViewOptions);
                config["Report:EnableParameterViewLookups"]="true";
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseViewOptions);
                config["Report:EnableParameterTableLookups"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseViewOptions);
                config["Report:EnableParameterTableLookups"]="true";
                var viewPage=await lookup.Options(catalog.GUID,viewSource,conditions:viewCondition);
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(viewPage.Options));
                Assert.Equal(viewPage.Options.ToArray(),(await lookup.Options(catalog.GUID,viewSource,search:"نهایی",conditions:viewCondition)).Options.ToArray());
                await lookup.VerifyValues(catalog.GUID,viewSource,new[]{"105"},conditions:viewCondition);
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,viewSource,"900"));
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.RequireValue(catalog.GUID,viewSource,"901"));
                var viewTargetQuery=await store.Create(new(1,catalog.GUID,"گزارش نمای گزینه‌ها",
                    "SELECT NumberValue FROM dbo.LabLookupOptions WHERE NumberValue = @number GROUP BY NumberValue",
                    new[]{new CustomQueryParameter("@number","عدد","integer",true,"user")}));
                var viewDesign=await designs.Create("طرح نمای گزینه‌ها",viewTargetQuery.QueryGuid,viewTargetQuery.RevisionGuid,new[]{1},
                    new Dictionary<string,string?>{{"@number","105"}});
                var viewTarget=Assert.Single(await profiles.Targets("query",viewDesign.Guid));
                var viewParameter=new ReportParameterDefinition(Guid.NewGuid(),"selectedNumber","integer","single",true,
                    new("عدد","select",0),"table",Array.Empty<ReportParameterOption>(),new("value",new[]{"105"}),new[]{viewTarget.Binding},viewSource);
                var viewDocument=new ReportParameterDocument(1,new[]{viewParameter});
                using(var optionsResponse=await http.PostAsJsonAsync(profileRoot+"/Options",new ParameterProfileOptionsQuery("query",viewDesign.Guid,viewSource,1,"نهایی")))
                {
                    optionsResponse.EnsureSuccessStatusCode();Assert.True(optionsResponse.Headers.CacheControl!.NoStore);
                    Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single((await optionsResponse.Content.ReadFromJsonAsync<ReportParameterLookupPage>())!.Options));
                }
                Assert.True((await ProfilePost<ReportParameterProfileValidation>("/Validate",new ParameterProfileValidateCommand("query",viewDesign.Guid,viewDocument,null))).Valid);
                var savedViewProfile=await ProfilePost<ReportParameterProfileDto>("",new ParameterProfileCreateCommand("پروفایل نمای گزینه‌ها","query",viewDesign.Guid,viewDocument,null));
                var openedView=await ProfilePost<ReportParameterProfileDto>("/Open",new ParameterProfileOpenQuery(savedViewProfile.Guid));
                Assert.Equal(viewSource,Assert.Single(openedView.Document.Parameters).TableSource);
                Assert.Empty(Assert.Single(openedView.Document.Parameters).Options);
                Assert.Equal("105",Assert.Single(Assert.Single((await ProfilePost<ReportParameterProfilePreview>("/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,null))).Rows)));
                using(var savedResponse=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(savedViewProfile.Guid,viewParameter.Id,1,"نهایی")))
                {
                    savedResponse.EnsureSuccessStatusCode();Assert.True(savedResponse.Headers.CacheControl!.NoStore);
                    Assert.Equal("105",Assert.Single((await savedResponse.Content.ReadFromJsonAsync<ReportParameterLookupPage>())!.Options).Value);
                }
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,
                    new[]{new ReportParameterInput(viewParameter.Id,new("value",new[]{"900"}))})))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:EnableParameterViewLookups"]="false";
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(savedViewProfile.Guid,viewParameter.Id)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,null)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:EnableParameterViewLookups"]="true";
                viewGrants[0].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                viewGrants[0].IsDelete=false;lookupGrants[0].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,null)))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                lookupGrants[0].IsDelete=false;labelGrant.IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                labelGrant.IsDelete=false;parentGrant.IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource,conditions:viewCondition));
                parentGrant.IsDelete=false;viewTable.EnableOrgLocationFilter=false;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                viewTable.EnableOrgLocationFilter=null;await db.SaveChangesAsync();
                // A column-level SQL denial must not be bypassed by executing the base table.
                foreach(var deniedColumn in new[]{"NumberValue","LabelValue","ParentValue","OrgLocationGUID","IsDeleted"})
                {
                    var column=SqlSourceMetadata.Quote(deniedColumn);
                    await source.ExecuteAsync("DENY SELECT ON OBJECT::dbo.LabLookupView ("+column+") TO "+principal);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource,conditions:viewCondition));
                    using(var denied=await http.PostAsJsonAsync(profileRoot+"/SavedOptions",new ParameterProfileSavedOptionsQuery(savedViewProfile.Guid,viewParameter.Id)))
                        Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                    using(var denied=await http.PostAsJsonAsync(profileRoot+"/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,null)))
                        Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                    // A column REVOKE can remain an exception to the object-level GRANT.
                    // Restore effective permission explicitly rather than weakening the verifier.
                    await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabLookupView ("+column+") TO "+principal);
                    await using(var restoredReader=new SqlConnection(reader.ConnectionString))
                    {
                        await restoredReader.OpenAsync();
                        Assert.Equal(1,await restoredReader.ExecuteScalarAsync<int>(
                            "SELECT HAS_PERMS_BY_NAME(N'dbo.LabLookupView',N'OBJECT',N'SELECT',@column,N'COLUMN')",
                            new{column=deniedColumn}));
                    }
                    Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,viewSource,conditions:viewCondition)).Options).Value);
                }
                await source.ExecuteAsync("REVOKE VIEW DEFINITION ON OBJECT::dbo.LabLookupView FROM "+principal);
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                await source.ExecuteAsync("GRANT VIEW DEFINITION ON OBJECT::dbo.LabLookupView TO "+principal);
                await source.ExecuteAsync("ALTER VIEW dbo.LabLookupView WITH SCHEMABINDING AS SELECT NumberValue, LabelValue, ParentValue, OrgLocationGUID, IsDeleted FROM dbo.LabLookupOptions WHERE NumberValue=105;");
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                await source.ExecuteAsync("ALTER VIEW dbo.LabLookupView WITH SCHEMABINDING AS SELECT NumberValue, LabelValue, ParentValue, OrgLocationGUID, IsDeleted FROM dbo.LabLookupOptions;");
                Assert.Equal("105",Assert.Single((await lookup.Options(catalog.GUID,viewSource,conditions:viewCondition)).Options).Value);
                config["Report:EnableParameterViewLookups"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.Options(catalog.GUID,viewSource));
                await lookup.RequireValue(catalog.GUID,numberSource,"105");
                // Real FK discovery uses trusted single-column constraints, never registered name guesses.
                await source.ExecuteAsync("""
                    CREATE TABLE dbo.LabFkParent(Id int NOT NULL PRIMARY KEY, OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL);
                    CREATE TABLE dbo.LabFkChild(Id int NOT NULL PRIMARY KEY, ParentId int NULL, OtherId int NULL,
                        OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL,
                        CONSTRAINT FK_LabFkChild_Parent FOREIGN KEY(ParentId) REFERENCES dbo.LabFkParent(Id));
                    ALTER TABLE dbo.LabFkChild WITH NOCHECK ADD CONSTRAINT FK_LabFkChild_Untrusted FOREIGN KEY(OtherId) REFERENCES dbo.LabFkParent(Id);
                    INSERT dbo.LabFkParent VALUES(1,@org,0),(2,@otherOrg,0),(3,@org,1);
                    INSERT dbo.LabFkChild VALUES(1,1,NULL,@org,0);
                    """,new{org,otherOrg});
                await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabFkParent TO "+principal+"; GRANT SELECT ON OBJECT::dbo.LabFkChild TO "+principal);
                var fkParentTable=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="پروژه‌های مرتبط",EnName="LabFkParent",Schema="dbo",KeyName="Id",CreatedByIP="",LastModifiedByIP=""};
                var fkChildTable=new Table{SqlDatabaseGUID=catalog.GUID,CategoryGUID=category.GUID,Name="ثبت پروژه",EnName="LabFkChild",Schema="dbo",KeyName="Id",CreatedByIP="",LastModifiedByIP=""};
                var fkParentField=new Field{TableGUID=fkParentTable.GUID,EnName="Id",Name="شناسه پروژه",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
                var fkChildField=new Field{TableGUID=fkChildTable.GUID,EnName="ParentId",Name="پروژه",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
                var fkOtherField=new Field{TableGUID=fkChildTable.GUID,EnName="OtherId",Name="سایر",FieldType="int",CreatedByIP="",LastModifiedByIP=""};
                var fkGrants=new[]{fkParentField,fkChildField,fkOtherField}.Select(field=>new Permission{FieldGuid=field.GUID,RoleGuid=role,OrglocationGUID=Guid.Empty,CreatedByIP="",LastModifiedByIP=""}).ToArray();
                db.AddRange(fkParentTable,fkChildTable);db.AddRange(fkParentField,fkChildField,fkOtherField);db.AddRange(fkGrants);await db.SaveChangesAsync();
                var fkOrigin=new ReportParameterTableSource(fkChildTable.GUID,fkChildField.GUID,"integer");
                var fkDestination=new ReportParameterTableSource(fkParentTable.GUID,fkParentField.GUID,"integer");
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                config["Report:EnableParameterFkSuggestions"]="true";
                var fkSuggestion=Assert.Single(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                Assert.Equal(new ReportParameterLookupSuggestion(fkDestination,"پروژه‌های مرتبط","شناسه پروژه"),fkSuggestion);
                Assert.Equal("1",Assert.Single((await lookup.Options(catalog.GUID,fkSuggestion.Source)).Options).Value);
                Assert.Empty(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin with{FieldGuid=fkOtherField.GUID}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.SuggestForeignKeys(Guid.NewGuid(),fkOrigin));
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                Assert.Empty(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                fkGrants[0].IsDelete=false;fkGrants[1].IsDelete=true;await db.SaveChangesAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                fkGrants[1].IsDelete=false;fkParentTable.EnableOrgLocationFilter=false;await db.SaveChangesAsync();
                Assert.Equal(fkDestination,Assert.Single(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin)).Source);
                fkParentTable.EnableOrgLocationFilter=null;await db.SaveChangesAsync();
                await source.ExecuteAsync("ALTER TABLE dbo.LabFkChild NOCHECK CONSTRAINT FK_LabFkChild_Parent;");
                Assert.Empty(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                await source.ExecuteAsync("ALTER TABLE dbo.LabFkChild WITH CHECK CHECK CONSTRAINT FK_LabFkChild_Parent;");
                Assert.Equal(fkDestination,Assert.Single(await lookup.SuggestForeignKeys(catalog.GUID,fkOrigin)).Source);
                // The public endpoint accepts only a binding belonging to the authorized pinned design.
                var fkDraft=new CustomQueryDraft(1,catalog.GUID,"گزارش رابطه",
                    "SELECT ParentId FROM dbo.LabFkChild WHERE ParentId = @chosen",
                    new[]{new CustomQueryParameter("@chosen","پروژه","integer",true,"user")});
                var fkQuery=await store.Create(fkDraft);
                var fkValues=new Dictionary<string,string?>{{"@chosen","1"}};
                var fkDesign=await designs.Create("طرح رابطه",fkQuery.QueryGuid,fkQuery.RevisionGuid,new[]{1},fkValues);
                var fkBinding=Assert.Single(await profiles.Targets("query",fkDesign.Guid)).Binding;
                var fkRequest=new ParameterProfileFkSuggestionsQuery("query",fkDesign.Guid,fkBinding);
                Assert.True((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseFkSuggestions);
                var fkResult=await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",fkRequest);
                Assert.False(fkResult.ExecutionAllowed);
                Assert.Equal(fkBinding,fkResult.Binding);Assert.Equal(fkDesign.Guid,fkResult.DesignGuid);
                Assert.Equal(fkSuggestion,Assert.Single(fkResult.Suggestions));
                foreach(var forged in new[]{fkBinding with{DatasetGuid=Guid.NewGuid()},fkBinding with{RevisionGuid=Guid.NewGuid()},
                    fkBinding with{SqlParameter="@missing"},fkBinding with{FieldGuid=fkOtherField.GUID}})
                    using(var denied=await http.PostAsJsonAsync(profileRoot+"/FkSuggestions",fkRequest with{Binding=forged}))
                        Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                var fkNext=await store.Save(fkQuery.QueryGuid,fkQuery.RevisionGuid,fkDraft with{Sql="SELECT ParentId FROM dbo.LabFkChild WHERE OtherId = @chosen"});
                Assert.Equal(fkSuggestion,Assert.Single((await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",fkRequest)).Suggestions));
                var fkNextDesign=await designs.Create("طرح بدون پیشنهاد",fkNext.QueryGuid,fkNext.RevisionGuid,new[]{1},fkValues);
                var fkNextBinding=Assert.Single(await profiles.Targets("query",fkNextDesign.Guid)).Binding;
                Assert.Empty((await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",new ParameterProfileFkSuggestionsQuery("query",fkNextDesign.Guid,fkNextBinding))).Suggestions);
                var fkLeftId=Guid.NewGuid();var fkRightId=Guid.NewGuid();
                var fkLeft=new CompositionSourceRef(fkLeftId,"table",fkParentTable.GUID,null,null,new[]{fkParentField.GUID},new Dictionary<string,string?>());
                var fkRight=new CompositionSourceRef(fkRightId,"query",null,fkQuery.QueryGuid,fkQuery.RevisionGuid,Array.Empty<Guid>(),fkValues);
                var fkComposition=await composedDesigns.Create("طرح ترکیبی رابطه",new CompositionDefinition(1,DefinitionOf(fkLeft),DefinitionOf(fkRight),"inner",
                    new[]{new DatasetJoinKey(new(fkLeftId,1),new(fkRightId,1))},new[]{new DatasetColumnRef(fkRightId,1)}),
                    new CompositionRuntimeValues(fkLeft.Values,fkRight.Values));
                var fkCompositionBinding=Assert.Single(await profiles.Targets("composition",fkComposition.Guid)).Binding;
                Assert.Equal(fkRightId,fkCompositionBinding.DatasetGuid);
                Assert.Equal(fkSuggestion,Assert.Single((await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",
                    new ParameterProfileFkSuggestionsQuery("composition",fkComposition.Guid,fkCompositionBinding))).Suggestions));
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                Assert.Empty((await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",fkRequest)).Suggestions);
                fkGrants[0].IsDelete=false;fkGrants[1].IsDelete=true;await db.SaveChangesAsync();
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/FkSuggestions",fkRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                fkGrants[1].IsDelete=false;await db.SaveChangesAsync();
                config["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString();
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/FkSuggestions",fkRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                config["Report:DemoOrganizationGuid"]=org.ToString();
                config["Report:EnableParameterFkSuggestions"]="false";
                Assert.False((await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!.CanUseFkSuggestions);
                using(var denied=await http.PostAsJsonAsync(profileRoot+"/FkSuggestions",fkRequest))
                    Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                await Assert.ThrowsAsync<ServiceExeption>(()=>lookup.SuggestForeignKeys(catalog.GUID,fkOrigin));
                await lookup.RequireValue(catalog.GUID,fkDestination,"1");
                // Semantic descriptor publishes derived compatibility only, never raw SQL metadata.
                flagGrant.IsDelete=false;decimalGrants[0].IsDelete=false;instantGrants[0].IsDelete=false;textGrants[0].IsDelete=false;
                await db.SaveChangesAsync();
                var descriptorRoute="/Report/Report/Designer/SourceDescriptor/"+lookupTable.GUID;
                var semantic=(await http.GetFromJsonAsync<SemanticSourceDescriptor>(descriptorRoute))!;
                Assert.Equal(1,semantic.ContractVersion);Assert.Equal("table",semantic.Kind);
                SemanticSourceField Hint(Guid id)=>Assert.Single(semantic.Fields.Where(f=>f.Guid==id));
                void ExpectHint(Field field,string? type,bool display=false)
                {
                    Assert.Equal(type==null?Array.Empty<string>():new[]{type},Hint(field.GUID).LookupTypes);
                    Assert.Equal(display,Hint(field.GUID).LookupDisplayAllowed);
                }
                ExpectHint(lookupFields[0],"integer");ExpectHint(lookupFields[1],"identifier");ExpectHint(lookupFields[2],"date");
                ExpectHint(flagField,"boolean");ExpectHint(decimalFields[0],"decimal");
                foreach(var field in decimalFields.Skip(1))ExpectHint(field,null);
                ExpectHint(instantFields[0],"datetime");
                foreach(var field in instantFields.Skip(1))ExpectHint(field,null);
                ExpectHint(textFields[0],"text",true);ExpectHint(textFields[1],"text",true);
                ExpectHint(textFields[2],null,true);ExpectHint(textFields[3],null);
                ExpectHint(labelField,"text",true);ExpectHint(longLabelField,null);
                // All role-filtered metadata used by the lookup designer must be non-cacheable.
                foreach(var metadataRoute in new[]{"/Report/Report/Designer/Catalogs",
                    "/Report/Report/Designer/Sources/"+catalog.GUID,descriptorRoute})
                {
                    using var metadataResponse=await http.GetAsync(metadataRoute);
                    metadataResponse.EnsureSuccessStatusCode();
                    Assert.True(metadataResponse.Headers.CacheControl?.NoStore==true);
                }
                var semanticJson=await http.GetStringAsync(descriptorRoute);
                foreach(var forbidden in new[]{"LabLookupOptions","NumberValue","WideValue","InstantValue","maxLength","precision","scale","systemTypeId"})
                    Assert.DoesNotContain(forbidden,semanticJson);
                var computedDescriptor=(await http.GetFromJsonAsync<SemanticSourceDescriptor>("/Report/Report/Designer/SourceDescriptor/"+table.GUID))!;
                var computedHint=Assert.Single(computedDescriptor.Fields.Where(f=>f.Guid==fields[2].GUID));
                Assert.Empty(computedHint.LookupTypes!);Assert.False(computedHint.LookupDisplayAllowed);
                var viewDescriptor=(await http.GetFromJsonAsync<SemanticSourceDescriptor>("/Report/Report/Designer/SourceDescriptor/"+viewTable.GUID))!;
                Assert.Equal("view",viewDescriptor.Kind);
                Assert.Equal(new[]{"integer"},Assert.Single(viewDescriptor.Fields.Where(f=>f.Guid==viewFields[0].GUID)).LookupTypes);
                lookupTable.EnableOrgLocationFilter=false;await db.SaveChangesAsync();
                var withoutScope=(await http.GetFromJsonAsync<SemanticSourceDescriptor>(descriptorRoute))!;
                foreach(var field in withoutScope.Fields)
                {
                    var original=Hint(field.Guid);
                    Assert.Equal(original.LookupTypes,field.LookupTypes);
                    Assert.Equal(original.LookupDisplayAllowed,field.LookupDisplayAllowed);
                }
                lookupTable.EnableOrgLocationFilter=null;textGrants[0].IsDelete=true;await db.SaveChangesAsync();
                var revoked=(await http.GetFromJsonAsync<SemanticSourceDescriptor>(descriptorRoute))!;
                Assert.DoesNotContain(revoked.Fields,f=>f.Guid==textFields[0].GUID);
                // Restore grants revoked by the preceding negative tests. Preflight runs in ordinary CI too.
                textGrants[0].IsDelete=false;
                await db.SaveChangesAsync();
                await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabRows TO "+principal);
                config["Report:EnableParameterTableLookups"]="true";
                config["Report:EnableParameterQueryLookups"]="true";
                config["Report:EnableParameterCascades"]="true";
                config["Report:EnableParameterQueryInputBindings"]="true";
                var browserAccess=(await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!;
                Assert.True(browserAccess.CanManageParameters&&browserAccess.CanUseTableOptions&&browserAccess.CanUseQueryOptions&&
                    browserAccess.CanUseParameterCascades&&browserAccess.CanUseQueryInputBindings);
                var originalPreview=await ProfilePost<ReportParameterProfilePreview>("/Preview",
                    new ParameterProfilePreviewQuery(boundProfile.Guid,CascadeInputs("5","105")));
                Assert.Equal("105",Assert.Single(Assert.Single(originalPreview.Rows)));
                var scalars=new[]{
                    new{type="boolean",designGuid=flagDesign.Guid,tableSource=flagSource,querySource=flagQuerySource,
                        values=new[]{"false","true"},selected="true",search="true"},
                    new{type="decimal",designGuid=decimalDesign.Guid,tableSource=decimalSource,querySource=decimalQuerySource,
                        values=new[]{"-0.12500000",precise},selected=precise,search="00000001"},
                    new{type="datetime",designGuid=instantDesign.Guid,tableSource=instantSource,querySource=instantQuerySource,
                        values=new[]{midnight,preciseInstant},selected=preciseInstant,search="1234567"},
                    new{type="text",designGuid=textDesign.Guid,tableSource=textSource,querySource=textQuerySource,
                        values=textValues,selected="پروژه %_[A]",search="%_[A]"}
                };
                foreach(var scalar in scalars)
                {
                    var tablePage=await lookup.Options(catalog.GUID,scalar.tableSource);
                    var queryPage=await queryLookup.Options(catalog.GUID,scalar.querySource);
                    Assert.Equal(scalar.values.OrderBy(v=>v,StringComparer.Ordinal),tablePage.Options.Select(v=>v.Value).OrderBy(v=>v,StringComparer.Ordinal));
                    Assert.Equal(tablePage.Options.ToArray(),queryPage.Options.ToArray());
                    Assert.Equal(scalar.selected,Assert.Single((await lookup.Options(catalog.GUID,scalar.tableSource,search:scalar.search)).Options).Value);
                    Assert.Equal(scalar.selected,Assert.Single((await queryLookup.Options(catalog.GUID,scalar.querySource,search:scalar.search)).Options).Value);
                    var targetsForBrowser=await ProfilePost<ReportParameterTargetCatalog>("/Targets",new ParameterProfileTargetsQuery("query",scalar.designGuid));
                    Assert.Equal(scalar.type,Assert.Single(targetsForBrowser.Targets).Type);
                }
                config["Report:EnableParameterViewLookups"]="true";
                config["Report:EnableParameterFkSuggestions"]="true";
                var relationAccess=(await http.GetFromJsonAsync<CustomQueryAuthorAccess>(root+"/Access"))!;
                Assert.True(relationAccess.CanUseViewOptions&&relationAccess.CanUseFkSuggestions);
                var viewBrowserPage=await ProfilePost<ReportParameterLookupPage>("/Options",
                    new ParameterProfileOptionsQuery("query",viewDesign.Guid,viewSource,1,"نهایی"));
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(viewBrowserPage.Options));
                Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(savedViewProfile.Guid,null)).Rows)));
                var relations=new[]{
                    new{kind="query",designGuid=fkDesign.Guid,selected="1"},
                    new{kind="composition",designGuid=fkComposition.Guid,selected="1"}
                };
                foreach(var relation in relations)
                {
                    var targetsForBrowser=await ProfilePost<ReportParameterTargetCatalog>("/Targets",new ParameterProfileTargetsQuery(relation.kind,relation.designGuid));
                    var binding=Assert.Single(targetsForBrowser.Targets).Binding;
                    var suggestion=Assert.Single((await ProfilePost<ReportParameterFkSuggestionResult>("/FkSuggestions",
                        new ParameterProfileFkSuggestionsQuery(relation.kind,relation.designGuid,binding))).Suggestions);
                    Assert.Equal(fkSuggestion,suggestion);
                    Assert.Equal(relation.selected,Assert.Single((await ProfilePost<ReportParameterLookupPage>("/Options",
                        new ParameterProfileOptionsQuery(relation.kind,relation.designGuid,suggestion.Source))).Options).Value);
                }
                // An authorized lookup/profile must not become usable under another organization or role.
                // All error responses must be non-cacheable too; do not disclose SQL or protected option values.
                var scopedRequests=new (string Route,object Body)[]{
                    ("/Targets",new ParameterProfileTargetsQuery("query",viewDesign.Guid)),
                    ("/Open",new ParameterProfileOpenQuery(savedViewProfile.Guid)),
                    ("/Preview",new ParameterProfilePreviewQuery(savedViewProfile.Guid,null)),
                    ("/SavedOptions",new ParameterProfileSavedOptionsQuery(savedViewProfile.Guid,viewParameter.Id,1,"نهایی")),
                    ("/Options",new ParameterProfileOptionsQuery("query",viewDesign.Guid,viewSource)),
                    ("/FkSuggestions",fkRequest),
                    ("/QueryOptions",queryOptionRequest),
                    ("/QuerySourceColumns",querySourceRequest),
                    ("/QuerySourceInputs",boundDeclarationRequest),
                    ("/BoundQuerySourceColumns",boundColumnRequest),
                    ("/DependentOptions",draftOptionRequest),
                    ("/DependentOptions",boundOptionRequest),
                    ("/Validate",new ParameterProfileValidateCommand("query",viewDesign.Guid,viewDocument,null))
                };
                async Task AssertScopedDenials()
                {
                    foreach(var request in scopedRequests)
                    {
                        using var denied=await http.PostAsJsonAsync(profileRoot+request.Route,request.Body);
                        Assert.Equal(HttpStatusCode.BadRequest,denied.StatusCode);
                        Assert.True(denied.Headers.CacheControl?.NoStore==true);
                        using var error=JsonDocument.Parse(await denied.Content.ReadAsStringAsync());
                        Assert.Equal(JsonValueKind.Object,error.RootElement.ValueKind);
                        Assert.Equal("message",Assert.Single(error.RootElement.EnumerateObject()).Name);
                        var message=error.RootElement.GetProperty("message").GetString();
                        Assert.False(string.IsNullOrWhiteSpace(message));
                        foreach(var forbidden in new[]{"LabLookupOptions","LabLookupView","LabFkParent","پروژه نهایی",password})
                            Assert.DoesNotContain(forbidden,message!);
                    }
                }
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await AssertScopedDenials();}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                try{await AssertScopedDenials();}
                finally{http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");}
                Assert.Equal("105",Assert.Single(Assert.Single((await ProfilePost<ReportParameterProfilePreview>("/Preview",
                    new ParameterProfilePreviewQuery(savedViewProfile.Guid,null))).Rows)));
                // RPT-35C.1: internal authoring source resolution only, using the real saved designs and grants.
                var independentResolver=new IndependentDatasetSourceResolver(db,store,service,composedDesigns,policy,external,config);
                var independentQuery=new IndependentDatasetReference(Guid.NewGuid(),"رابطه مستقل","query",fkDesign.Guid);
                var independentJoin=new IndependentDatasetReference(Guid.NewGuid(),"ترکیب مستقل","composition",fkComposition.Guid);
                var repeatedJoin=independentJoin with{DatasetGuid=Guid.NewGuid(),Label="ترکیب دوم"};
                var independentManifest=new IndependentDatasetManifest(1,new[]{independentQuery,independentJoin,repeatedJoin});
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Capture(independentManifest));
                async Task<CustomQueryAuthorAccess> IndependentAccess()
                {
                    using var response=await http.GetAsync(root+"/Access");
                    response.EnsureSuccessStatusCode();
                    Assert.True(response.Headers.CacheControl?.NoStore==true);
                    var access=(await response.Content.ReadFromJsonAsync<CustomQueryAuthorAccess>())!;
                    Assert.False(access.ExecutionAllowed);
                    return access;
                }
                var independentOff=await IndependentAccess();
                Assert.True(independentOff.CanAuthor&&independentOff.CanDesign&&independentOff.CanCompose);
                Assert.False(independentOff.CanUseIndependentReports);
                Assert.False(independentOff.CanUseIndependentLookups);
                config["Report:EnableIndependentDatasetDesigns"]="true";
                Assert.True((await IndependentAccess()).CanUseIndependentReports);
                Assert.False((await IndependentAccess()).CanUseIndependentLookups);
                config["Report:EnableQueryReportDesigns"]="false";
                try
                {
                    var compositionOnly=await IndependentAccess();
                    Assert.True(compositionOnly.CanUseIndependentReports&&compositionOnly.CanCompose);
                    Assert.False(compositionOnly.CanDesign);
                    config["Report:EnableComposedReportDesigns"]="false";
                    try{Assert.False((await IndependentAccess()).CanUseIndependentReports);}
                    finally{config["Report:EnableComposedReportDesigns"]="true";}
                }
                finally{config["Report:EnableQueryReportDesigns"]="true";}
                config["Report:EnableComposedReportDesigns"]="false";
                try
                {
                    var queryOnly=await IndependentAccess();
                    Assert.True(queryOnly.CanUseIndependentReports&&queryOnly.CanDesign);
                    Assert.False(queryOnly.CanCompose);
                }
                finally{config["Report:EnableComposedReportDesigns"]="true";}
                foreach(var flag in new[]{"EnableCustomQueryDrafts","EnableCustomQueryMetadata","EnableCustomQueryPreview"})
                {
                    config["Report:"+flag]="false";
                    try
                    {
                        var deniedAccess=await IndependentAccess();
                        Assert.False(deniedAccess.CanUseIndependentReports);
                        Assert.False(deniedAccess.CanUseIndependentLookups);
                    }
                    finally{config["Report:"+flag]="true";}
                }
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                try
                {
                    var deniedAuthor=await IndependentAccess();
                    Assert.False(deniedAuthor.CanAuthor);
                    Assert.False(deniedAuthor.CanUseIndependentReports);
                    Assert.False(deniedAuthor.CanUseIndependentLookups);
                }
                finally{http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");}
                var independentResolved=await independentResolver.Capture(independentManifest);
                Assert.False(independentResolved.MetadataVerified);Assert.False(independentResolved.ExecutionAllowed);
                Assert.Equal(catalog.GUID,independentResolved.Identity.CatalogGuid);
                Assert.Equal(3,independentResolved.TargetCatalog.Targets.Count);
                Assert.Equal(3,independentResolved.Identity.Routes.Count);
                Assert.Equal(3,independentResolved.Identity.Routes.Select(r=>r.TargetInstanceGuid).Distinct().Count());
                Assert.Equal(independentQuery.DatasetGuid,independentResolved.Identity.Routes[0].TargetInstanceGuid);
                Assert.All(independentResolved.Identity.Routes,r=>Assert.Equal(fkQuery.RevisionGuid,r.RevisionGuid));
                Assert.All(independentResolved.Identity.Routes.Skip(1),r=>Assert.Equal(fkRightId,r.SourceInstanceGuid));
                var reopenedIndependent=await independentResolver.Reopen(JsonSerializer.Deserialize<IndependentDatasetIdentity>(
                    JsonSerializer.Serialize(independentResolved.Identity))!);
                Assert.Equal(independentResolved.Identity.Routes.ToArray(),reopenedIndependent.Identity.Routes.ToArray());
                Assert.Equal(independentResolved.TargetCatalog.Targets.ToArray(),reopenedIndependent.TargetCatalog.Targets.ToArray());
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Capture(new(1,new[]{
                    independentQuery with{DesignGuid=Guid.NewGuid()}})));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Capture(new(1,new[]{
                    independentQuery with{SourceKind="composition"}})));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity with{
                    Routes=independentResolved.Identity.Routes.Skip(1).ToArray()}));
                config["Report:EnableComposedReportDesigns"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));
                config["Report:EnableComposedReportDesigns"]="true";
                config["Report:EnableQueryReportDesigns"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));
                config["Report:EnableQueryReportDesigns"]="true";
                // Table side field grant and query registration/field scope must be current.
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));}
                finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                fkGrants[1].IsDelete=true;fkGrants[2].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));}
                finally{fkGrants[1].IsDelete=false;fkGrants[2].IsDelete=false;await db.SaveChangesAsync();}
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));}
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                using(var canceled=new CancellationTokenSource())
                {
                    canceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentResolver.Reopen(independentResolved.Identity,canceled.Token));
                }
                Assert.Equal(independentResolved.Identity.Routes.ToArray(),(await independentResolver.Reopen(independentResolved.Identity)).Identity.Routes.ToArray());
                // RPT-35C.2: bind once, then verify every saved schema under the restricted connection.
                var independentPreflight=new IndependentDatasetPreflight(independentResolver,designs,composedDesigns,policy,external,config,lookup,queryLookup);
                var independentParam=new ReportParameterDefinition(Guid.NewGuid(),"chosen","integer","single",true,
                    new("پروژه","number",0),"free",Array.Empty<ReportParameterOption>(),new("value",new[]{"1"}),
                    independentResolved.TargetCatalog.Targets.Select(t=>t.Binding).ToArray());
                var independentDocument=new ReportParameterDocument(1,new[]{independentParam});
                var preflight=await independentPreflight.Verify(independentResolved.Identity,independentDocument,null);
                Assert.True(preflight.MetadataVerified);Assert.False(preflight.ExecutionAllowed);
                Assert.Equal(independentManifest.Datasets.Select(d=>d.DatasetGuid),preflight.Schemas.Select(s=>s.DatasetGuid));
                Assert.Equal(independentResolved.Identity.Routes.ToArray(),preflight.Identity.Routes.ToArray());
                Assert.All(preflight.Schemas,s=>Assert.Equal(1,Assert.Single(s.Columns).Ordinal));
                Assert.All(preflight.Schemas,s=>Assert.Equal(56,Assert.Single(s.Columns).SqlType));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,
                    independentDocument with{Parameters=new[]{independentParam with{Default=null}}},null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,independentDocument,
                    new[]{new ReportParameterInput(independentParam.Id,new("value",new[]{"1 OR 1=1"}))}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,
                    independentDocument with{Parameters=new[]{independentParam with{Bindings=independentParam.Bindings.Take(1).ToArray()}}},null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,
                    independentDocument with{Parameters=new[]{independentParam with{ValueSource="table",Presentation=new("پروژه","select",0),TableSource=fkDestination}}},null));
                // Discovery still sees another available field, but live verification must deny the exact used field.
                fkGrants[1].IsDelete=true;await db.SaveChangesAsync();
                try
                {
                    Assert.False((await independentResolver.Reopen(independentResolved.Identity)).MetadataVerified);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,independentDocument,null));
                }
                finally{fkGrants[1].IsDelete=false;await db.SaveChangesAsync();}
                await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabFkChild FROM "+principal);
                try
                {
                    Assert.False((await independentResolver.Reopen(independentResolved.Identity)).MetadataVerified);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,independentDocument,null));
                }
                finally{await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabFkChild TO "+principal);}
                var orderedReference=new IndependentDatasetReference(Guid.NewGuid(),"ستون‌های مرتب","query",design.Guid);
                var orderedResolution=await independentResolver.Capture(new(1,new[]{orderedReference}));
                var orderedTarget=Assert.Single(orderedResolution.TargetCatalog.Targets);
                var orderedParameter=new ReportParameterDefinition(Guid.NewGuid(),"minimum","decimal","single",true,
                    new("حداقل","number",0),"free",Array.Empty<ReportParameterOption>(),new("value",new[]{"0.1"}),new[]{orderedTarget.Binding});
                var orderedDocument=new ReportParameterDocument(1,new[]{orderedParameter});
                var orderedSchema=Assert.Single((await independentPreflight.Verify(orderedResolution.Identity,orderedDocument,null)).Schemas);
                Assert.Equal(new[]{1,2},orderedSchema.Columns.Select(c=>c.Ordinal));
                Assert.Equal(design.SelectedOrdinals.Select(n=>design.Columns[n-1].Label),orderedSchema.Columns.Select(c=>c.Label));
                await source.ExecuteAsync("ALTER TABLE dbo.LabRows ALTER COLUMN Id bigint NOT NULL");
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(orderedResolution.Identity,orderedDocument,null));}
                finally{await source.ExecuteAsync("ALTER TABLE dbo.LabRows ALTER COLUMN Id int NOT NULL");}
                Assert.Equal(orderedSchema.Columns.ToArray(),Assert.Single((await independentPreflight.Verify(
                    orderedResolution.Identity,orderedDocument,null)).Schemas).Columns.ToArray());
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,independentDocument,null));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                using(var preflightCanceled=new CancellationTokenSource())
                {
                    preflightCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentPreflight.Verify(
                        independentResolved.Identity,independentDocument,null,preflightCanceled.Token));
                }
                Assert.Equal(preflight.Schemas.SelectMany(s=>s.Columns).ToArray(),(await independentPreflight.Verify(
                    independentResolved.Identity,independentDocument,null)).Schemas.SelectMany(s=>s.Columns).ToArray());
                // RPT-35C.3a: exercise EF storage against the replayed additive SQL upgrade.
                var independentRow=new IndependentReportDesign{Name="گزارش مستقل",OwnerRoleGuid=role,OrganizationGuid=org,
                    CatalogGuid=catalog.GUID,Created=DateTime.UtcNow,IdentityJson=JsonSerializer.Serialize(preflight.Identity),
                    ParameterJson=JsonSerializer.Serialize(independentDocument),SchemaJson=JsonSerializer.Serialize(preflight.Schemas)};
                db.IndependentReportDesign.Add(independentRow);
                var independentRows=preflight.Identity.Manifest.Datasets.Select((d,i)=>new IndependentReportDataset{
                    ReportDesignGuid=independentRow.GUID,DatasetGuid=d.DatasetGuid,Position=i,Created=DateTime.UtcNow,
                    QueryDesignGuid=d.SourceKind=="query"?d.DesignGuid:null,
                    ComposedDesignGuid=d.SourceKind=="composition"?d.DesignGuid:null}).ToArray();
                db.IndependentReportDataset.AddRange(independentRows);
                await db.SaveChangesAsync();
                await using(var freshIndependent=new ApplicationDbContext(options,new AuthService(accessor)))
                {
                    var stored=await freshIndependent.IndependentReportDesign.AsNoTracking().SingleAsync(r=>r.GUID==independentRow.GUID);
                    Assert.Equal(independentRow.IdentityJson,stored.IdentityJson);
                    Assert.Equal(independentRow.ParameterJson,stored.ParameterJson);
                    Assert.Equal(independentRow.SchemaJson,stored.SchemaJson);
                    var refs=await freshIndependent.IndependentReportDataset.AsNoTracking().Where(r=>r.ReportDesignGuid==stored.GUID)
                        .OrderBy(r=>r.Position).ToArrayAsync();
                    Assert.Equal(independentRows.Select(r=>r.DatasetGuid),refs.Select(r=>r.DatasetGuid));
                    Assert.Equal(fkDesign.Guid,refs[0].QueryDesignGuid);
                    Assert.All(refs.Skip(1),r=>Assert.Equal(fkComposition.Guid,r.ComposedDesignGuid));
                }
                const string insertIndependentRef="""
                    INSERT INTO dbo.IndependentReportDataset(GUID,Created,ReportDesignGuid,DatasetGuid,Position,QueryDesignGuid,ComposedDesignGuid)
                    VALUES(NEWID(),SYSUTCDATETIME(),@parent,@dataset,@position,@query,@composed);
                    """;
                async Task RejectIndependentRef(Guid parent,Guid dataset,int position,Guid? query,Guid? composed)
                {
                    await Assert.ThrowsAsync<SqlException>(async()=>{await source.ExecuteAsync(insertIndependentRef,
                        new{parent,dataset,position,query,composed});});
                }
                await RejectIndependentRef(independentRow.GUID,independentRows[0].DatasetGuid,3,fkDesign.Guid,null);
                await RejectIndependentRef(independentRow.GUID,Guid.NewGuid(),0,fkDesign.Guid,null);
                await RejectIndependentRef(independentRow.GUID,Guid.NewGuid(),8,fkDesign.Guid,null);
                await RejectIndependentRef(independentRow.GUID,Guid.NewGuid(),3,null,null);
                await RejectIndependentRef(independentRow.GUID,Guid.NewGuid(),3,fkDesign.Guid,fkComposition.Guid);
                await RejectIndependentRef(independentRow.GUID,Guid.NewGuid(),3,Guid.NewGuid(),null);
                await RejectIndependentRef(Guid.NewGuid(),Guid.NewGuid(),3,fkDesign.Guid,null);
                await Assert.ThrowsAsync<SqlException>(async()=>{await source.ExecuteAsync(
                    "DELETE FROM dbo.IndependentReportDesign WHERE GUID=@id",new{id=independentRow.GUID});});
                await Assert.ThrowsAsync<SqlException>(async()=>{await source.ExecuteAsync(
                    "DELETE FROM dbo.QueryReportDesign WHERE GUID=@id",new{id=fkDesign.Guid});});
                await Assert.ThrowsAsync<SqlException>(async()=>{await source.ExecuteAsync(
                    "DELETE FROM dbo.ComposedReportDesign WHERE GUID=@id",new{id=fkComposition.Guid});});
                Assert.Equal(3,await db.IndependentReportDataset.CountAsync(r=>r.ReportDesignGuid==independentRow.GUID));
                // RPT-35C.3b: persist through the author-scoped service and verify from a fresh context.
                var independentStore=new IndependentReportDesignStore(db,independentPreflight,store,policy,external,config);
                var noDefaultDocument=new ReportParameterDocument(1,new[]{independentParam with{Default=null}});
                const string independentSample="938271234";
                var independentInputs=new[]{new ReportParameterInput(independentParam.Id,new("value",new[]{independentSample}))};
                var reportCount=await db.IndependentReportDesign.CountAsync();
                var referenceCount=await db.IndependentReportDataset.CountAsync();
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Create("طرح نامعتبر",independentResolved.Identity,noDefaultDocument,null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Create(" ",independentResolved.Identity,noDefaultDocument,independentInputs));
                Assert.Equal(reportCount,await db.IndependentReportDesign.CountAsync());
                Assert.Equal(referenceCount,await db.IndependentReportDataset.CountAsync());
                var savedIndependent=await independentStore.Create("  گزارش چند مجموعه داده  ",independentResolved.Identity,
                    noDefaultDocument,independentInputs);
                Assert.Equal("گزارش چند مجموعه داده",savedIndependent.Name);
                Assert.True(savedIndependent.MetadataVerified);Assert.False(savedIndependent.ExecutionAllowed);
                Assert.Equal(reportCount+1,await db.IndependentReportDesign.CountAsync());
                Assert.Equal(referenceCount+3,await db.IndependentReportDataset.CountAsync());
                Assert.Equal(independentResolved.Identity.Routes.ToArray(),savedIndependent.Identity.Routes.ToArray());
                Assert.Contains((await independentStore.List(1)).Items,d=>d.Guid==savedIndependent.Guid);
                // A single paged inventory: ordinary and independent rows share filters/order/pagination.
                var combinedRequest=new ReportWithPaginationQuery{IncludeIndependent=true,PageSize=1,SortBy="Name",IsDescending=false};
                var combinedFirst=await ReportLibrary.Read(db.Report,independentStore,combinedRequest,default);
                var combinedAll=await ReportLibrary.Read(db.Report,independentStore,combinedRequest with{PageSize=100},default);
                Assert.Equal(combinedAll.TotalCount,combinedFirst.TotalCount);
                Assert.Equal(combinedAll.Data.First(),Assert.Single(combinedFirst.Data));
                var combinedSecond=await ReportLibrary.Read(db.Report,independentStore,combinedRequest with{PageNumber=2},default);
                Assert.Equal(combinedAll.Data.ElementAt(1),Assert.Single(combinedSecond.Data));
                Assert.Contains(combinedAll.Data,r=>r.ReportKind=="standard");
                Assert.Contains(combinedAll.Data,r=>r.GUID==savedIndependent.Guid&&r.ReportKind=="independent");
                var nameFilter=new Application.Common.Models.Filter{FilterBy="name",OperatorType="equals",Value=savedIndependent.Name};
                var combinedFiltered=await ReportLibrary.Read(db.Report,independentStore,combinedRequest with{Filters=new(){nameFilter}},default);
                Assert.Equal(savedIndependent.Guid,Assert.Single(combinedFiltered.Data).GUID);

                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.List(0));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(Guid.NewGuid(),independentInputs));
                var persistedIndependent=await db.IndependentReportDesign.AsNoTracking().SingleAsync(d=>d.GUID==savedIndependent.Guid);
                Assert.DoesNotContain(independentSample,persistedIndependent.IdentityJson+persistedIndependent.ParameterJson+persistedIndependent.SchemaJson);
                Assert.DoesNotContain("dbo.LabFkChild",persistedIndependent.IdentityJson+persistedIndependent.ParameterJson+persistedIndependent.SchemaJson);
                await using(var freshStoreDb=new ApplicationDbContext(options,new AuthService(accessor)))
                {
                    var p35Policy=new ReportFieldPolicy(freshStoreDb,external);
                    var p35Drafts=new CustomQueryDraftStore(freshStoreDb,p35Policy,external,config);
                    var p35Verifier=new CustomQueryMetadataVerifier(config);
                    var p35Metadata=new CustomQueryMetadataService(freshStoreDb,p35Drafts,p35Policy,external,config,p35Verifier);
                    var p35Composition=new CustomQueryCompositionService(freshStoreDb,p35Drafts,p35Policy,external,config,p35Verifier);
                    var p35Queries=new QueryReportDesignService(freshStoreDb,p35Metadata,config);
                    var p35Composed=new ComposedReportDesignService(freshStoreDb,p35Composition,p35Drafts,p35Policy,external,config);
                    var p35Resolver=new IndependentDatasetSourceResolver(freshStoreDb,p35Drafts,p35Metadata,p35Composed,p35Policy,external,config);
                    var p35Preflight=new IndependentDatasetPreflight(p35Resolver,p35Queries,p35Composed,p35Policy,external,config,
                        new ReportParameterTableLookup(freshStoreDb,p35Policy,external,p35Drafts,config,p35Verifier),
                        new ReportParameterQueryLookup(p35Metadata,config,p35Verifier));
                    var p35Store=new IndependentReportDesignStore(freshStoreDb,p35Preflight,p35Drafts,p35Policy,external,config);
                    var openedIndependent=await p35Store.Open(savedIndependent.Guid,independentInputs);
                    Assert.Equal(savedIndependent.Identity.Routes.ToArray(),openedIndependent.Identity.Routes.ToArray());
                    Assert.Equal(savedIndependent.Schemas.SelectMany(s=>s.Columns).ToArray(),
                        openedIndependent.Schemas.SelectMany(s=>s.Columns).ToArray());
                    Assert.Null(Assert.Single(openedIndependent.Parameters.Parameters).Default);
                    Assert.Equal(independentParam.Bindings.ToArray(),Assert.Single(openedIndependent.Parameters.Parameters).Bindings.ToArray());
                }
                // A valid relational FK is not sufficient if it disagrees with the immutable definition.
                var firstStoredReference=await db.IndependentReportDataset.AsNoTracking().SingleAsync(d=>d.ReportDesignGuid==savedIndependent.Guid&&d.Position==0);
                await source.ExecuteAsync("UPDATE dbo.IndependentReportDataset SET Position=7 WHERE GUID=@id",new{id=firstStoredReference.GUID});
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));}
                finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportDataset SET Position=0 WHERE GUID=@id",new{id=firstStoredReference.GUID});}
                var alteredSchemas=savedIndependent.Schemas.Select((s,i)=>i==0?s with{
                    Columns=s.Columns.Select(c=>c with{Label="عنوان دستکاری‌شده"}).ToArray()}:s).ToArray();
                await source.ExecuteAsync("UPDATE dbo.IndependentReportDesign SET SchemaJson=@json WHERE GUID=@id",
                    new{json=JsonSerializer.Serialize(alteredSchemas,new JsonSerializerOptions(JsonSerializerDefaults.Web)),id=savedIndependent.Guid});
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));}
                finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportDesign SET SchemaJson=@json WHERE GUID=@id",
                    new{json=persistedIndependent.SchemaJson,id=savedIndependent.Guid});}
                await source.ExecuteAsync("UPDATE dbo.IndependentReportDesign SET IdentityJson=N'{' WHERE GUID=@id",new{id=savedIndependent.Guid});
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));}
                finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportDesign SET IdentityJson=@json WHERE GUID=@id",
                    new{json=persistedIndependent.IdentityJson,id=savedIndependent.Guid});}
                fkGrants[1].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));}
                finally{fkGrants[1].IsDelete=false;await db.SaveChangesAsync();}
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try
                {
                    Assert.Empty((await independentStore.List(1)).Items);
                    var scopedLibrary=await ReportLibrary.Read(db.Report,independentStore,combinedRequest with{PageSize=100},default);
                    Assert.All(scopedLibrary.Data,r=>Assert.Equal("standard",r.ReportKind));
                    Assert.Equal(await db.Report.CountAsync(),scopedLibrary.TotalCount);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Create("طرح غیرمجاز",independentResolved.Identity,noDefaultDocument,independentInputs));
                }
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try
                {
                    Assert.Empty((await independentStore.List(1)).Items);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));
                }
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                using(var storeCanceled=new CancellationTokenSource())
                {
                    storeCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentStore.Create(
                        "لغو شده",independentResolved.Identity,noDefaultDocument,independentInputs,storeCanceled.Token));
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentStore.Open(
                        savedIndependent.Guid,independentInputs,storeCanceled.Token));
                }
                Assert.Equal(savedIndependent.Guid,(await independentStore.Open(savedIndependent.Guid,independentInputs)).Guid);
                Assert.Equal(reportCount+1,await db.IndependentReportDesign.CountAsync());
                Assert.Equal(referenceCount+3,await db.IndependentReportDataset.CountAsync());
                // RPT-35D.1: execute independently from a saved scoped container and typed inputs.
                var independentPreview=new IndependentReportPreviewService(independentStore,independentResolver,designs,composedDesigns,policy,external,config,lookup,queryLookup);
                var chosenOne=new[]{new ReportParameterInput(independentParam.Id,new("value",new[]{"1"}))};
                var previewIndependent=await independentPreview.Preview(savedIndependent.Guid,chosenOne);
                Assert.Equal(savedIndependent.Guid,previewIndependent.Guid);
                Assert.True(previewIndependent.MetadataVerified);
                Assert.Equal(800,previewIndependent.TotalPreviewLimit);
                Assert.Equal(independentManifest.Datasets.Select(d=>d.DatasetGuid),previewIndependent.Datasets.Select(d=>d.DatasetGuid));
                Assert.Equal(independentManifest.Datasets.Select(d=>d.Label),previewIndependent.Datasets.Select(d=>d.Label));
                Assert.All(previewIndependent.Datasets,d=>{
                    Assert.Equal("1",Assert.Single(Assert.Single(d.Rows)));
                    Assert.Equal(1,Assert.Single(d.Columns).Ordinal);
                    Assert.False(d.HasMore);
                });
                var noMatch=await independentPreview.Preview(savedIndependent.Guid,independentInputs);
                Assert.All(noMatch.Datasets,d=>Assert.Empty(d.Rows));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,new[]{
                    new ReportParameterInput(Guid.NewGuid(),new("value",new[]{"1"}))}));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(Guid.NewGuid(),chosenOne));

                // Same design appears twice with different values; no shared SQL-name collision.
                var repeatedQuery=independentQuery with{DatasetGuid=Guid.NewGuid(),Label="رابطه دوم"};
                var mixedResolution=await independentResolver.Capture(new(1,new[]{independentQuery,repeatedQuery,independentJoin}));
                var firstTargets=mixedResolution.TargetCatalog.Targets.Where(t=>t.Binding.DatasetGuid!=repeatedQuery.DatasetGuid).Select(t=>t.Binding).ToArray();
                var otherTarget=Assert.Single(mixedResolution.TargetCatalog.Targets.Where(t=>t.Binding.DatasetGuid==repeatedQuery.DatasetGuid));
                var mixedFirst=independentParam with{Bindings=firstTargets};
                var mixedSecond=independentParam with{Id=Guid.NewGuid(),Key="other",Default=new("value",new[]{"2"}),Bindings=new[]{otherTarget.Binding}};
                var mixedSaved=await independentStore.Create("گزارش منابع تکراری",mixedResolution.Identity,
                    new(1,new[]{mixedFirst,mixedSecond}),null);
                var mixedPreview=await independentPreview.Preview(mixedSaved.Guid,null);
                Assert.Equal("1",Assert.Single(Assert.Single(mixedPreview.Datasets[0].Rows)));
                Assert.Empty(mixedPreview.Datasets[1].Rows);
                Assert.Equal("1",Assert.Single(Assert.Single(mixedPreview.Datasets[2].Rows)));

                // Separate dataset outputs retain independent schemas, selected column ordering and row limits.
                var wideQuery=new IndependentDatasetReference(Guid.NewGuid(),"ستون‌های مرتب","query",design.Guid);
                var wideJoin=new IndependentDatasetReference(Guid.NewGuid(),"ترکیب دو کوئری","composition",savedTwo.Guid);
                var wideResolution=await independentResolver.Capture(new(1,new[]{wideQuery,wideJoin}));
                var wideLeft=Assert.Single(wideResolution.Identity.Routes.Where(r=>r.DatasetGuid==wideJoin.DatasetGuid&&r.SourceInstanceGuid==twoDefinition.Left.InstanceGuid));
                var wideRight=Assert.Single(wideResolution.Identity.Routes.Where(r=>r.DatasetGuid==wideJoin.DatasetGuid&&r.SourceInstanceGuid==twoDefinition.Right.InstanceGuid));
                var sharedDecimal=orderedParameter with{Bindings=wideResolution.TargetCatalog.Targets.Where(t=>
                    t.Binding.DatasetGuid==wideQuery.DatasetGuid||t.Binding.DatasetGuid==wideLeft.TargetInstanceGuid).Select(t=>t.Binding).ToArray()};
                var rightDecimal=orderedParameter with{Id=Guid.NewGuid(),Key="rightMinimum",Default=new("value",new[]{"13"}),
                    Bindings=wideResolution.TargetCatalog.Targets.Where(t=>t.Binding.DatasetGuid==wideRight.TargetInstanceGuid).Select(t=>t.Binding).ToArray()};
                var wideSaved=await independentStore.Create("گزارش چند خروجی",wideResolution.Identity,new(1,new[]{sharedDecimal,rightDecimal}),null);
                var widePreview=await independentPreview.Preview(wideSaved.Guid,null);
                var independentExpectedProjection=await designs.Preview(design.Guid,values);
                Assert.Equal(independentExpectedProjection.Rows.SelectMany(r=>r).ToArray(),widePreview.Datasets[0].Rows.SelectMany(r=>r).ToArray());
                Assert.Equal(independentExpectedProjection.HasMore,widePreview.Datasets[0].HasMore);
                Assert.Equal(design.SelectedOrdinals.Select(n=>design.Columns[n-1].Label),widePreview.Datasets[0].Columns.Select(c=>c.Label));
                Assert.Equal(100,widePreview.Datasets[1].Rows.Count);
                Assert.True(widePreview.Datasets[1].HasMore);
                Assert.All(widePreview.Datasets[1].Rows,r=>Assert.Equal(new string?[]{"12.34",null},r));
                Assert.Equal(2,widePreview.Datasets[1].Columns.Count);

                // RPT-36B.4: orchestrate actual footer totals from saved independent report bindings.
                static IndependentFooterRequest FooterRequestFor(IndependentDatasetSchema schema)
                {
                    var columns=schema.Columns.Select(col=>new TableLayoutColumn(Guid.NewGuid(),
                        TableLayoutField.From(col),120,"end")).ToArray();
                    var table=new ReportTableLayout(1,Guid.NewGuid(),schema.DatasetGuid,columns,
                        columns.Select(col=>new TableHeaderNode(Guid.NewGuid(),"عنوان",col.ColumnGuid,Array.Empty<TableHeaderNode>())).ToArray(),true);
                    TableFooterRow Row(string operation,Guid? value=null)=>new(new[]{
                        new TableFooterCell(Guid.NewGuid(),columns[0].ColumnGuid,columns.Length,"aggregate",Operation:operation,ValueColumnGuid:value)
                    });
                    return new(table,new ReportTableFooter(1,table.TableGuid,table.DatasetGuid,"dataset",null,new[]{
                        Row("sum",columns[0].ColumnGuid),Row("sum",columns[^1].ColumnGuid),Row("countRows")
                    }));
                }
                var wideFooters=wideSaved.Schemas.Select(FooterRequestFor).Reverse().ToArray();

                // RPT-36D.1: independent layout persistence, without modifying saved data sources.
                var layoutStore=new IndependentReportLayoutStore(db,independentStore,policy,external,config);
                var layoutRuntime=new IndependentReportLayoutRuntime(layoutStore,independentPreview,policy,external,config);
                var layoutDocument=new IndependentLayoutDocument(1,wideFooters.Select((req,i)=>{
                    if(i==0)
                    {
                        var grouping=new TableGrouping(1,Guid.NewGuid(),new[]{req.Table.Columns[0].ColumnGuid});
                        return new IndependentTableDesign(req.Table,req.Footer with{Scope="group",GroupGuid=grouping.GroupingGuid},grouping);
                    }
                    return new IndependentTableDesign(req.Table,req.Footer);
                }).ToArray());
                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));
                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,null,layoutDocument,null));
                config["Report:EnableIndependentTableLayouts"]="true";
                try
                {
                    Assert.Null(await layoutStore.Open(wideSaved.Guid,null));
                    var unconfiguredPreview=await layoutRuntime.Preview(wideSaved.Guid,null);
                    Assert.Null(unconfiguredPreview.RevisionGuid);Assert.Empty(unconfiguredPreview.Tables);
                    Assert.Equal(wideSaved.Guid,unconfiguredPreview.Preview.Guid);
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,Guid.NewGuid(),layoutDocument,null));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,null,
                        layoutDocument with{Tables=new[]{layoutDocument.Tables[0],layoutDocument.Tables[0]}},null));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,null,
                        layoutDocument with{Tables=new[]{layoutDocument.Tables[0] with{Grouping=null}}},null));
                    var savedLayout=await layoutStore.Save(wideSaved.Guid,null,layoutDocument,null);
                    Assert.Equal(wideSaved.Guid,savedLayout.ReportGuid);Assert.NotEqual(Guid.Empty,savedLayout.RevisionGuid);
                    Assert.Equal(layoutDocument.Tables.Select(t=>t.Table.TableGuid),savedLayout.Document.Tables.Select(t=>t.Table.TableGuid));
                    Assert.Equal(layoutDocument.Tables[0].Grouping!.GroupingGuid,savedLayout.Document.Tables[0].Grouping!.GroupingGuid);
                    // RPT-36D.4: full footer and group totals share the same source read as the capped sample.
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));
                    config["Report:EnableTableFooterDatasetTotals"]="true";
                    try
                    {
                        var rendered=await layoutRuntime.Preview(wideSaved.Guid,null);
                        Assert.Equal(savedLayout.RevisionGuid,rendered.RevisionGuid);
                        Assert.Equal(wideSaved.Guid,rendered.ReportGuid);
                        Assert.Equal(savedLayout.Document.Tables.Select(t=>t.Table.TableGuid),rendered.Tables.Select(t=>t.Header.Layout.TableGuid));
                        Assert.All(rendered.Preview.Datasets,d=>{Assert.Equal(100,d.Rows.Count);Assert.True(d.HasMore);});
                        var group=Assert.Single(rendered.Tables[0].Groups);
                        Assert.Equal("12.34",Assert.Single(group.Key));
                        Assert.Equal(104,group.RowCount);
                        Assert.Equal(new string?[]{"1283.36",null,"104"},group.Cells.Select(cell=>cell.Value));
                        Assert.Empty(rendered.Tables[0].Cells);
                        Assert.Empty(rendered.Tables[1].Groups);
                        Assert.Equal(new[]{"104","1283.36","104"},rendered.Tables[1].Cells.Select(cell=>cell.Value));
                        config["Report:EnableIndependentLayoutExport"]="true";
                        try
                        {
                            var snapshot=await layoutRuntime.CaptureExport(wideSaved.Guid,savedLayout.RevisionGuid,null);
                            var grouped=Assert.Single(snapshot.Datasets.Where(d=>d.Table?.Footer?.Scope=="group"));
                            Assert.Equal(104,grouped.Rows.Count);
                            Assert.Equal(100,grouped.PreviewSampleRowCount);
                            Assert.Equal(group.RowCount,Assert.Single(grouped.Table!.Groups).RowCount);
                            Assert.Equal(group.Cells.Select(c=>c.Value),Assert.Single(grouped.Table.Groups).Cells.Select(c=>c.Value));
                            var emptyExport=await layoutRuntime.CaptureExport(wideSaved.Guid,savedLayout.RevisionGuid,
                                new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                            Assert.All(emptyExport.Datasets,d=>Assert.Empty(d.Rows));
                            Assert.All(emptyExport.Datasets,d=>Assert.Equal(0,d.PreviewSampleRowCount));
                            // RPT-36E.7d: capture the real saved query and composed
                            // datasets as one private, revision-pinned spool set.
                            var multiSpoolRoot=Directory.CreateTempSubdirectory("report-multi-spool-").FullName;
                            config["ReportExport:Jobs:Spool:Root"]=multiSpoolRoot;
                            config["ReportExport:Jobs:Spool:Enabled"]="true";
                            try
                            {
                                var streamingSource=new IndependentReportStreamingSource(independentStore,layoutStore,
                                    independentResolver,designs,composedDesigns,policy,external,config,lookup,queryLookup);
                                var capture=new IndependentReportSpoolCapture(streamingSource,new IndependentExportRowSpoolStorage(config),config);
                                await Assert.ThrowsAsync<ServiceExeption>(()=>capture.Capture(wideSaved.Guid,savedLayout.RevisionGuid,null));
                                config["Report:EnableIndependentStreaming"]="true";
                                await Assert.ThrowsAsync<ServiceExeption>(()=>capture.Capture(wideSaved.Guid,Guid.NewGuid(),null));
                                long firstBytes;
                                await using(var spooled=await capture.Capture(wideSaved.Guid,savedLayout.RevisionGuid,null))
                                {
                                    Assert.Equal(wideSaved.Guid,spooled.Report.ReportGuid);
                                    Assert.Equal(savedLayout.RevisionGuid,spooled.Report.RevisionGuid);
                                    Assert.Equal(JsonSerializer.Serialize(savedLayout.Document),JsonSerializer.Serialize(spooled.Report.Layout));
                                    Assert.Equal(wideSaved.Schemas.Select(s=>s.DatasetGuid),spooled.Datasets.Select(d=>d.Dataset.DatasetGuid));
                                    Assert.Equal(2,spooled.Datasets.Count);
                                    firstBytes=spooled.Datasets[0].Rows.Bytes;
                                    Assert.True(firstBytes>0&&spooled.Bytes>firstBytes);
                                    foreach(var dataset in spooled.Datasets)
                                    {
                                        var expected=Assert.Single(wideSaved.Schemas.Where(s=>s.DatasetGuid==dataset.Dataset.DatasetGuid));
                                        Assert.Equal(expected.Columns.ToArray(),dataset.Dataset.Columns.ToArray());
                                        Assert.Equal(104L,dataset.Rows.Rows);
                                        var isQuery=dataset.Dataset.DatasetGuid==wideQuery.DatasetGuid;
                                        Assert.Equal(104L,await dataset.Rows.Replay((row,token)=>{
                                            Assert.Equal(isQuery?new string?[]{"1","12.34"}:new string?[]{"12.34",null},row.ToArray());
                                            return ValueTask.CompletedTask;
                                        }));
                                        var spoolTable=Assert.Single(savedLayout.Document.Tables.Where(t=>t.Table.DatasetGuid==dataset.Dataset.DatasetGuid));
                                        if(spoolTable.Footer?.Scope=="dataset")
                                        {
                                            var streamingFooter=await dataset.EvaluateFooter(spoolTable);
                                            var buffered=Assert.Single(snapshot.Datasets.Where(d=>d.DatasetGuid==dataset.Dataset.DatasetGuid));
                                            Assert.Equal(buffered.Table!.Cells.ToArray(),streamingFooter.Cells.ToArray());
                                        }
                                        else if(spoolTable.Footer?.Scope=="group")
                                        {
                                            var buffered=Assert.Single(snapshot.Datasets.Where(d=>d.DatasetGuid==dataset.Dataset.DatasetGuid));
                                            var expectedGroups=buffered.Table!.Groups;
                                            var streamedGroups=new List<TableStreamingGroupSubtotal>();
                                            Assert.Equal((long)expectedGroups.Count,await dataset.EvaluateGroups(spoolTable,
                                                (subtotal,token)=>{streamedGroups.Add(subtotal);return ValueTask.CompletedTask;},1));
                                            for(var gi=0;gi<expectedGroups.Count;gi++)
                                            {
                                                Assert.Equal(expectedGroups[gi].Key.ToArray(),streamedGroups[gi].Key.ToArray());
                                                Assert.Equal((long)expectedGroups[gi].RowCount,streamedGroups[gi].RowCount);
                                                Assert.Equal(expectedGroups[gi].Cells.ToArray(),streamedGroups[gi].Cells.ToArray());
                                            }
                                            config["ReportExport:Jobs:Spool:Sort:Enabled"]="true";
                                            config["ReportExport:Jobs:Spool:Sort:MaxRunRows"]="17";
                                            try
                                            {
                                                var externalGrouping=new IndependentExternalGroupEvaluator(
                                                    new IndependentExportExternalSort(new IndependentExportRowSpoolStorage(config),config),config);
                                                var sortedGroups=new List<TableStreamingGroupSubtotal>();
                                                Assert.Equal((long)expectedGroups.Count,await externalGrouping.Evaluate(dataset,spoolTable,
                                                    (subtotal,token)=>{sortedGroups.Add(subtotal);return ValueTask.CompletedTask;}));
                                                for(var si=0;si<expectedGroups.Count;si++)
                                                {
                                                    Assert.Equal(expectedGroups[si].Key.ToArray(),sortedGroups[si].Key.ToArray());
                                                    Assert.Equal((long)expectedGroups[si].RowCount,sortedGroups[si].RowCount);
                                                    Assert.Equal(expectedGroups[si].Cells.ToArray(),sortedGroups[si].Cells.ToArray());
                                                }
                                            }
                                            finally
                                            {
                                                config["ReportExport:Jobs:Spool:Sort:Enabled"]="false";
                                                config["ReportExport:Jobs:Spool:Sort:MaxRunRows"]=null;
                                            }
                                        }
                                    }
                                    config["ReportExport:Jobs:Spool:Sort:Enabled"]="true";
                                    config["ReportExport:Jobs:StreamingCsv:Enabled"]="true";
                                    try
                                    {
                                        var csvRenderer=new IndependentStreamingCsvArchive(new IndependentExternalGroupEvaluator(
                                            new IndependentExportExternalSort(new IndependentExportRowSpoolStorage(config),config),config),config);
                                        using var csvStream=new MemoryStream();
                                        await csvRenderer.Render(spooled,csvStream);
                                        using var bufferedCsvStream=new MemoryStream(IndependentReportCsvArchive.Render(snapshot));
                                        using var csvZip=new System.IO.Compression.ZipArchive(csvStream,System.IO.Compression.ZipArchiveMode.Read,true);
                                        using var bufferedCsvZip=new System.IO.Compression.ZipArchive(bufferedCsvStream,System.IO.Compression.ZipArchiveMode.Read,true);
                                        Assert.Equal(bufferedCsvZip.Entries.Count,csvZip.Entries.Count);
                                        foreach(var csvEntry in csvZip.Entries)
                                        {
                                            using var csvReader=new StreamReader(csvEntry.Open());
                                            using var expectedCsvReader=new StreamReader(bufferedCsvZip.GetEntry(csvEntry.FullName)!.Open());
                                            Assert.Equal(await expectedCsvReader.ReadToEndAsync(),await csvReader.ReadToEndAsync());
                                        }
                                        config["ReportExport:Jobs:StreamingExcel:Enabled"]="true";
                                        try
                                        {
                                            var excelRenderer=new IndependentStreamingExcel(new IndependentExternalGroupEvaluator(
                                                new IndependentExportExternalSort(new IndependentExportRowSpoolStorage(config),config),config),config);
                                            using var excelStream=new MemoryStream();
                                            await excelRenderer.Render(spooled,excelStream);
                                            using var excelZip=new System.IO.Compression.ZipArchive(excelStream,System.IO.Compression.ZipArchiveMode.Read,true);
                                            System.Xml.Linq.XNamespace excelNs="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                                            System.Xml.Linq.XDocument ExcelPart(string name)
                                            {
                                                using var entry=excelZip.GetEntry(name)!.Open();
                                                return System.Xml.Linq.XDocument.Load(entry);
                                            }
                                            var workbook=ExcelPart("xl/workbook.xml");
                                            var sheetNames=workbook.Descendants(excelNs+"sheet").ToArray();
                                            for(var di=0;di<snapshot.Datasets.Count;di++)
                                            {
                                                var dataName="داده "+(di+1).ToString("D2",System.Globalization.CultureInfo.InvariantCulture)+"-1";
                                                var sheetId=(string?)Assert.Single(sheetNames.Where(s=>(string?)s.Attribute("name")==dataName)).Attribute("sheetId");
                                                var sheet=ExcelPart("xl/worksheets/sheet"+sheetId+".xml");
                                                var exported=snapshot.Datasets[di];
                                                var body=sheet.Descendants(excelNs+"row").Skip(exported.Table?.Header.HeaderRows??1).ToArray();
                                                Assert.Equal(exported.Rows.Count,body.Length);
                                                for(var ri=0;ri<body.Length;ri++)
                                                {
                                                    var excelRowValues=body[ri].Elements(excelNs+"c").Select(c=>
                                                        c.Element(excelNs+"v")?.Value??c.Element(excelNs+"is")?.Element(excelNs+"t")?.Value).ToArray();
                                                    Assert.Equal(exported.Rows[ri].ToArray(),excelRowValues);
                                                }
                                            }
                                        }
                                        finally{config["ReportExport:Jobs:StreamingExcel:Enabled"]="false";}
                                    }
                                    finally
                                    {
                                        config["ReportExport:Jobs:Spool:Sort:Enabled"]="false";
                                        config["ReportExport:Jobs:StreamingCsv:Enabled"]="false";
                                    }
                                }
                                Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                // Bind the worker renderer to the exact authorized definition,
                                // revision, role and organization, not a second unpinned read.
                                var workerDefinition=await independentStore.Open(wideSaved.Guid,null);
                                var workerLayout=await layoutStore.Open(wideSaved.Guid,null);
                                var workerStamp=IndependentExportDefinitionStamp.Compute(workerDefinition,workerLayout);
                                var workerOwner=new IndependentExportOwner(Guid.NewGuid(),policy.Role!.Value,
                                    await external.GetCurrentOrgLocation());
                                IndependentExportJobRequest Request(string format,string? stamp=null,IndependentExportOwner? owner=null)
                                    =>IndependentExportJobRequest.Freeze(owner??workerOwner,wideSaved.Guid,savedLayout.RevisionGuid,
                                        stamp??workerStamp,format,Guid.NewGuid(),null);
                                var workerGroups=new IndependentExternalGroupEvaluator(
                                    new IndependentExportExternalSort(new IndependentExportRowSpoolStorage(config),config),config);
                                var workerAccess=new StreamingRendererTestAccess(workerOwner);
                                // This test double only records the access boundary; real
                                // SQL scope and source permissions remain those of the fixture.
                                var workerRenderer=new IndependentExportStreamingRenderer(capture,
                                    new IndependentStreamingCsvArchive(workerGroups,config),
                                    new IndependentStreamingExcel(workerGroups,config),
                                    new IndependentStreamingPdf(new IndependentStreamingPdfChunks(workerGroups,config),config),
                                    null!,workerAccess,config);
                                config["ReportExport:Jobs:Renderer:Root"]=multiSpoolRoot;
                                config["ReportExport:Jobs:Spool:Sort:Enabled"]="true";
                                config["ReportExport:Jobs:StreamingCsv:Enabled"]="true";
                                config["ReportExport:Jobs:StreamingExcel:Enabled"]="true";
                                try
                                {
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>workerRenderer.Render(Request("csv")));
                                    Assert.Equal(0,workerAccess.Calls);
                                    config["ReportExport:Jobs:Renderer:Enabled"]="true";
                                    foreach(var format in new[]{"csv","xlsx"})
                                    {
                                        var beforeCalls=workerAccess.Calls;
                                        await using(var output=await workerRenderer.Render(Request(format)))
                                        {
                                            Assert.True(output.CanRead);Assert.False(output.CanWrite);Assert.Equal(0L,output.Position);
                                            using var archive=new System.IO.Compression.ZipArchive(output,System.IO.Compression.ZipArchiveMode.Read,true);
                                            Assert.NotNull(archive.GetEntry(format=="csv"?"report-index.csv":"xl/workbook.xml"));
                                            Assert.Equal(beforeCalls+2,workerAccess.Calls);
                                        }
                                        Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                    }
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>capture.CapturePinned(Request("csv",new string('0',64))));
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>capture.CapturePinned(Request("csv",owner:workerOwner with{Role=Guid.NewGuid()})));
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>capture.CapturePinned(Request("csv",owner:workerOwner with{Organization=Guid.NewGuid()})));
                                    Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                    config["ReportExport:Jobs:Renderer:MaxOutputBytes"]="64";
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>workerRenderer.Render(Request("xlsx")));
                                    Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                    config["ReportExport:Jobs:Renderer:MaxOutputBytes"]=null;
                                    workerAccess.DenyAt=workerAccess.Calls+2;
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>workerRenderer.Render(Request("csv")));
                                    Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                    // Construct independent report dependencies with an explicit
                                    // background identity scope and no HTTP principal or demo role.
                                    var identityAuthority=new ExportIdentityFixture(workerOwner);
                                    using var identityScope=await IndependentExportExecutionScope.Open(workerOwner,identityAuthority,
                                        IndependentExportAccessOperation.Execute);
                                    var jobExternal=new ExternalService(new EmptyExportAccessor(),builder.Environment,config,identityScope);
                                    var jobPolicy=new ReportFieldPolicy(db,jobExternal);
                                    var jobDrafts=new CustomQueryDraftStore(db,jobPolicy,jobExternal,config);
                                    var jobMetadata=new CustomQueryMetadataService(db,jobDrafts,jobPolicy,jobExternal,config,new CustomQueryMetadataVerifier(config));
                                    var jobDesigns=new QueryReportDesignService(db,jobMetadata,config);
                                    var jobComposition=new CustomQueryCompositionService(db,jobDrafts,jobPolicy,jobExternal,config,new CustomQueryMetadataVerifier(config));
                                    var jobComposed=new ComposedReportDesignService(db,jobComposition,jobDrafts,jobPolicy,jobExternal,config);
                                    var jobLookup=new ReportParameterTableLookup(db,jobPolicy,jobExternal,jobDrafts,config,new CustomQueryMetadataVerifier(config));
                                    var jobQueryLookup=new ReportParameterQueryLookup(jobMetadata,config,new CustomQueryMetadataVerifier(config));
                                    var jobResolver=new IndependentDatasetSourceResolver(db,jobDrafts,jobMetadata,jobComposed,jobPolicy,jobExternal,config);
                                    var jobPreflight=new IndependentDatasetPreflight(jobResolver,jobDesigns,jobComposed,jobPolicy,jobExternal,config,jobLookup,jobQueryLookup);
                                    var jobReports=new IndependentReportDesignStore(db,jobPreflight,jobDrafts,jobPolicy,jobExternal,config);
                                    var jobLayouts=new IndependentReportLayoutStore(db,jobReports,jobPolicy,jobExternal,config);
                                    var currentAccess=new IndependentExportCurrentAccess(identityScope,jobExternal,jobReports,jobLayouts,null!,config);
                                    config["ReportExport:Jobs:Enabled"]="true";
                                    config["ReportExport:Jobs:Storage:Enabled"]="true";
                                    try
                                    {
                                        var pinnedRequest=Request("csv");
                                        await currentAccess.RequireCurrent(pinnedRequest,IndependentExportAccessOperation.Publish);
                                        Assert.Equal(3,identityAuthority.Calls);
                                        await Assert.ThrowsAsync<ServiceExeption>(()=>currentAccess.RequireCurrent(
                                            Request("csv",new string('0',64)),IndependentExportAccessOperation.Download));
                                        identityAuthority.DenyAt=identityAuthority.Calls+2;
                                        await Assert.ThrowsAsync<ServiceExeption>(()=>currentAccess.RequireCurrent(
                                            pinnedRequest,IndependentExportAccessOperation.Download));
                                        identityAuthority.DenyAt=int.MaxValue;
                                        // Exercise the real factory with the SQL fixture: fresh
                                        // data contexts, no request identity, private CSV/XLSX.
                                        var factory=new IndependentExportJobScopeFactory(options,identityAuthority,builder.Environment,config,
                                            new PrintFontFixtureRegistry(),new OtsPrintFontSanitizer(config),
                                            new PrivateCustomPrintFontStorage(config),new PrintPreviewFixtureRenderer());
                                        await Assert.ThrowsAsync<ServiceExeption>(()=>factory.Open(
                                            Request("csv",owner:workerOwner with{User=Guid.NewGuid()})));
                                        // Admission uses the concrete authorization and pinning graph,
                                        // then a separate metadata context for transactional enqueue.
                                        var admissionCaller=new AdmissionCaller(workerOwner);
                                        var admissionKey=Guid.NewGuid();
                                        async Task<IndependentExportJobView> Admit(Guid? revision,string format,
                                            IReadOnlyList<ReportParameterInput>? supplied=null)
                                        {
                                            await using var jobDb=new ApplicationDbContext(options,null!);
                                            var admission=new IndependentExportJobAdmission(
                                                new IndependentExportJobRepository(jobDb,TimeProvider.System),admissionCaller,factory,config);
                                            return await admission.Enqueue(wideSaved.Guid,revision,format,admissionKey,supplied);
                                        }
                                        await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"csv"));
                                        config["ReportExport:Jobs:Management:Enabled"]="true";
                                        config["ReportExport:Jobs:Admission:Enabled"]="true";
                                        try
                                        {
                                            admissionCaller.Owner=null;
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"csv"));
                                            admissionCaller.Owner=workerOwner with{Organization=Guid.NewGuid()};
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"csv"));
                                            admissionCaller.Owner=workerOwner;
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(Guid.NewGuid(),"csv"));
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(null,"csv"));
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"invalid"));
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"csv",
                                                new[]{new ReportParameterInput(Guid.Empty,new("value",new[]{"1"}))}));
                                            await using var jobVerify=new ApplicationDbContext(options,null!);
                                            var repo=new IndependentExportJobRepository(jobVerify,TimeProvider.System);
                                            Assert.False(await jobVerify.IndependentExportJob.AnyAsync());
                                            var admitted=await Admit(savedLayout.RevisionGuid,"csv");
                                            Assert.Equal("Queued",admitted.Status);
                                            Assert.False(admitted.CanDownload);
                                            Assert.Equal(admitted.Id,(await Admit(savedLayout.RevisionGuid,"csv")).Id);
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"xlsx"));
                                            var stored=await repo.Find(workerOwner,admitted.Id);
                                            Assert.NotNull(stored);
                                            Assert.Equal(workerStamp,stored.Request.DefinitionStamp);
                                            Assert.Equal(savedLayout.RevisionGuid,stored.Request.RevisionGuid);
                                            Assert.Equal(admissionKey,stored.Request.IdempotencyKey);
                                            Assert.Equal(workerOwner,stored.Request.Owner);
                                            Assert.Equal(1,await jobVerify.IndependentExportJob.CountAsync());
                                            Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                            identityAuthority.DenyAt=identityAuthority.Calls+1;
                                            try{await Assert.ThrowsAsync<ServiceExeption>(()=>Admit(savedLayout.RevisionGuid,"csv"));}
                                            finally{identityAuthority.DenyAt=int.MaxValue;}
                                            Assert.NotNull(await repo.Cancel(workerOwner,admitted.Id,admitted.Revision));
                                        }
                                        finally
                                        {
                                            config["ReportExport:Jobs:Admission:Enabled"]="false";
                                            config["ReportExport:Jobs:Management:Enabled"]="false";
                                        }
                                        var firstScope=await factory.Open(pinnedRequest);
                                        await using(firstScope)
                                        {
                                            await firstScope.Access.RequireCurrent(pinnedRequest,IndependentExportAccessOperation.Execute);
                                            await using var jobOutput=await firstScope.Renderer.Render(pinnedRequest);
                                            using var archive=new System.IO.Compression.ZipArchive(jobOutput,System.IO.Compression.ZipArchiveMode.Read,true);
                                            Assert.NotNull(archive.GetEntry("report-index.csv"));
                                        }
                                        Assert.Throws<ObjectDisposedException>(()=>{_=firstScope.Access;});
                                        Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                        var xlsxRequest=Request("xlsx");
                                        await using(var secondScope=await factory.Open(xlsxRequest))
                                        {
                                            Assert.NotSame(firstScope,secondScope);
                                            await using var jobOutput=await secondScope.Renderer.Render(xlsxRequest);
                                            using var archive=new System.IO.Compression.ZipArchive(jobOutput,System.IO.Compression.ZipArchiveMode.Read,true);
                                            Assert.NotNull(archive.GetEntry("xl/workbook.xml"));
                                        }
                                        Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                        // Persist and execute concrete report jobs through the actual
                                        // worker, then download through the authorized management facade.
                                        // Only the company membership authority remains a fixture.
                                        var artifactRoot=Directory.CreateTempSubdirectory("report-real-job-artifacts-").FullName;
                                        config["ReportExport:Jobs:Storage:Root"]=artifactRoot;
                                        config["ReportExport:Jobs:Management:Enabled"]="true";
                                        config["ReportExport:Jobs:Admission:Enabled"]="true";
                                        try
                                        {
                                            var clock=TimeProvider.System;
                                            var storage=new IndependentExportArtifactStorage(config,clock);
                                            async Task<IndependentExportJobView> Process(string format,
                                                IndependentExportJobScopeFactory realFactory,CancellationToken ct)
                                            {
                                                var caller=new AdmissionCaller(workerOwner);
                                                IndependentExportJobView queued;
                                                await using(var admissionDb=new ApplicationDbContext(options,null!))
                                                {
                                                    var admission=new IndependentExportJobAdmission(
                                                        new IndependentExportJobRepository(admissionDb,clock),caller,realFactory,config);
                                                    queued=await admission.Enqueue(wideSaved.Guid,savedLayout.RevisionGuid,
                                                        format,Guid.NewGuid(),null,ct);
                                                }
                                                Assert.Equal("Queued",queued.Status);
                                                await using(var workerDb=new ApplicationDbContext(options,null!))
                                                {
                                                    var worker=new IndependentExportWorker(new IndependentExportJobRepository(workerDb,clock),
                                                        storage,realFactory,config,clock);
                                                    Assert.Equal(IndependentExportWorkerResult.Succeeded,await worker.RunOne(ct));
                                                }
                                                await using var verifyDb=new ApplicationDbContext(options,null!);
                                                var repository=new IndependentExportJobRepository(verifyDb,clock);
                                                var done=await repository.Find(workerOwner,queued.Id,ct);
                                                Assert.NotNull(done);
                                                Assert.Equal(IndependentExportJobStatus.Succeeded,done.Status);
                                                Assert.Equal(workerStamp,done.Request.DefinitionStamp);
                                                Assert.Equal(1,done.Attempts);
                                                Assert.NotNull(done.Artifact);
                                                var management=new IndependentExportJobManagement(repository,storage,realFactory,caller,config,clock);
                                                var view=await management.Status(queued.Id,ct);
                                                Assert.True(view.CanDownload);
                                                caller.Owner=workerOwner with{Organization=Guid.NewGuid()};
                                                await Assert.ThrowsAsync<ServiceExeption>(()=>management.Download(queued.Id,ct));
                                                return view;
                                            }
                                            async Task<Stream> Download(IndependentExportJobView view,
                                                IndependentExportJobScopeFactory realFactory,CancellationToken ct)
                                            {
                                                await using var downloadDb=new ApplicationDbContext(options,null!);
                                                var management=new IndependentExportJobManagement(
                                                    new IndependentExportJobRepository(downloadDb,clock),storage,realFactory,
                                                    new AdmissionCaller(workerOwner),config,clock);
                                                return await management.Download(view.Id,ct);
                                            }
                                            using var jobBudget=new CancellationTokenSource(TimeSpan.FromMinutes(3));
                                            var jobToken=jobBudget.Token;
                                            var csvJob=await Process("csv",factory,jobToken);
                                            await using(var csvFile=await Download(csvJob,factory,jobToken))
                                            using(var csvZip=new System.IO.Compression.ZipArchive(csvFile,System.IO.Compression.ZipArchiveMode.Read,true))
                                            using(var expectedBytes=new MemoryStream(IndependentReportCsvArchive.Render(snapshot)))
                                            using(var expectedZip=new System.IO.Compression.ZipArchive(expectedBytes,System.IO.Compression.ZipArchiveMode.Read))
                                            {
                                                Assert.Equal(expectedZip.Entries.Count,csvZip.Entries.Count);
                                                foreach(var entry in expectedZip.Entries)
                                                {
                                                    using var expectedReader=new StreamReader(entry.Open());
                                                    using var actualReader=new StreamReader(csvZip.GetEntry(entry.FullName)!.Open());
                                                    Assert.Equal(await expectedReader.ReadToEndAsync(jobToken),await actualReader.ReadToEndAsync(jobToken));
                                                }
                                            }
                                            var excelJob=await Process("xlsx",factory,jobToken);
                                            await using(var excelFile=await Download(excelJob,factory,jobToken))
                                            using(var excelZip=new System.IO.Compression.ZipArchive(excelFile,System.IO.Compression.ZipArchiveMode.Read,true))
                                            {
                                                System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                                                System.Xml.Linq.XDocument Part(string name)
                                                {
                                                    using var entry=excelZip.GetEntry(name)!.Open();
                                                    return System.Xml.Linq.XDocument.Load(entry);
                                                }
                                                var sheets=Part("xl/workbook.xml").Descendants(ns+"sheet").ToArray();
                                                for(var di=0;di<snapshot.Datasets.Count;di++)
                                                {
                                                    var name="داده "+(di+1).ToString("D2",System.Globalization.CultureInfo.InvariantCulture)+"-1";
                                                    var sheetId=(string?)Assert.Single(sheets.Where(s=>(string?)s.Attribute("name")==name)).Attribute("sheetId");
                                                    var exported=snapshot.Datasets[di];
                                                    var rows=Part("xl/worksheets/sheet"+sheetId+".xml").Descendants(ns+"row")
                                                        .Skip(exported.Table?.Header.HeaderRows??1).ToArray();
                                                    Assert.Equal(104,rows.Length);
                                                    Assert.Equal(exported.Rows.Count,rows.Length);
                                                    for(var ri=0;ri<rows.Length;ri++)
                                                        Assert.Equal(exported.Rows[ri].ToArray(),rows[ri].Elements(ns+"c").Select(c=>
                                                            c.Element(ns+"v")?.Value??c.Element(ns+"is")?.Element(ns+"t")?.Value).ToArray());
                                                }
                                            }
                                            Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                            if(printBrowser)
                                            {
                                                // Native Chromium and bundled Poppler are mandatory in the paired fixture.
                                                config["ReportExport:Pdf:Enabled"]="true";
                                                config["ReportExport:Jobs:StreamingPdf:Enabled"]="true";
                                                config["ReportExport:Jobs:StreamingPdf:AssemblyEnabled"]="true";
                                                config["ReportExport:Jobs:StreamingPdf:WorkingRoot"]=multiSpoolRoot;
                                                config["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]="60";
                                                // The Chromium packaging script does not include the optional
                                                // native merger bundle. CI provisions the trusted OS tools.
                                                config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]=Environment.GetEnvironmentVariable("REPORT_TEST_PDFUNITE");
                                                config["ReportExport:Jobs:StreamingPdf:PdfInfoPath"]=Environment.GetEnvironmentVariable("REPORT_TEST_PDFINFO");
                                                try
                                                {
                                                    // Fail with the actual provisioning error rather than only
                                                    // observing the worker's intentionally generic failure.
                                                    _=new IndependentPdfPageMerger(config);
                                                    var nativeFactory=new IndependentExportJobScopeFactory(options,identityAuthority,builder.Environment,config,
                                                        app.Services.GetRequiredService<IIndependentPrintFontRegistry>(),new OtsPrintFontSanitizer(config),
                                                        new PrivateCustomPrintFontStorage(config),app.Services.GetRequiredService<IIndependentReportPdfRenderer>());
                                                    using var pdfBudget=new CancellationTokenSource(TimeSpan.FromMinutes(4));
                                                    var pdfToken=pdfBudget.Token;
                                                    var pdfJob=await Process("pdf",nativeFactory,pdfToken);
                                                    var path=Path.Combine(multiSpoolRoot,"verified-job.pdf");
                                                    try
                                                    {
                                                        await using(var pdf=await Download(pdfJob,nativeFactory,pdfToken))
                                                        {
                                                            var signature=new byte[5];
                                                            await pdf.ReadExactlyAsync(signature,pdfToken);
                                                            Assert.True(signature.AsSpan().SequenceEqual("%PDF-"u8));
                                                            pdf.Position=0;
                                                            await using var file=new FileStream(path,FileMode.CreateNew,FileAccess.Write);
                                                            await pdf.CopyToAsync(file,pdfToken);
                                                        }
                                                        Assert.True(new FileInfo(path).Length>1024);
                                                        Assert.True(await new IndependentPdfPageMerger(config).Pages(path,pdfToken)>=6);
                                                        using var process=new System.Diagnostics.Process{StartInfo=new System.Diagnostics.ProcessStartInfo{
                                                            FileName="pdftotext",UseShellExecute=false,RedirectStandardOutput=true,
                                                            RedirectStandardError=true,StandardOutputEncoding=System.Text.Encoding.UTF8}};
                                                        process.StartInfo.ArgumentList.Add("-layout");
                                                        process.StartInfo.ArgumentList.Add(path);
                                                        process.StartInfo.ArgumentList.Add("-");
                                                        Assert.True(process.Start());
                                                        var output=process.StandardOutput.ReadToEndAsync();
                                                        var error=process.StandardError.ReadToEndAsync();
                                                        try{await process.WaitForExitAsync(pdfToken);}
                                                        catch(OperationCanceledException){process.Kill(true);throw;}
                                                        Assert.True(process.ExitCode==0,await error);
                                                        var text=await output;
                                                        Assert.Contains("12.34",text);
                                                        Assert.Contains("1283.36",text);
                                                        Assert.Contains("104",text);
                                                    }
                                                    finally{File.Delete(path);}
                                                }
                                                finally
                                                {
                                                    config["ReportExport:Pdf:Enabled"]="false";
                                                    config["ReportExport:Jobs:StreamingPdf:Enabled"]="false";
                                                    config["ReportExport:Jobs:StreamingPdf:AssemblyEnabled"]="false";
                                                    config["ReportExport:Jobs:StreamingPdf:WorkingRoot"]=null;
                                                    config["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]=null;
                                                    config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]=null;
                                                    config["ReportExport:Jobs:StreamingPdf:PdfInfoPath"]=null;
                                                }
                                                Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                            }
                                            Assert.Equal(printBrowser?3:2,Directory.GetFiles(artifactRoot,"*.artifact",SearchOption.AllDirectories).Length);
                                            Assert.Empty(Directory.GetFiles(artifactRoot,".stage-*",SearchOption.AllDirectories));
                                        }
                                        finally
                                        {
                                            config["ReportExport:Jobs:Admission:Enabled"]="false";
                                            config["ReportExport:Jobs:Management:Enabled"]="false";
                                            config["ReportExport:Jobs:Storage:Root"]=null;
                                            Directory.Delete(artifactRoot,true);
                                        }
                                        // Revoke one source field after the job was pinned.
                                        grants[1].IsDelete=true;await db.SaveChangesAsync();
                                        try
                                        {
                                            await Assert.ThrowsAsync<ServiceExeption>(()=>currentAccess.RequireCurrent(
                                                pinnedRequest,IndependentExportAccessOperation.Download));
                                        }
                                        finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                                    }
                                    finally
                                    {
                                        config["ReportExport:Jobs:Enabled"]="false";
                                        config["ReportExport:Jobs:Storage:Enabled"]="false";
                                    }
                                }
                                finally
                                {
                                    config["ReportExport:Jobs:Renderer:Enabled"]="false";
                                    config["ReportExport:Jobs:Renderer:Root"]=null;
                                    config["ReportExport:Jobs:Renderer:MaxOutputBytes"]=null;
                                    config["ReportExport:Jobs:Spool:Sort:Enabled"]="false";
                                    config["ReportExport:Jobs:StreamingCsv:Enabled"]="false";
                                    config["ReportExport:Jobs:StreamingExcel:Enabled"]="false";
                                }
                                // The cumulative budget must fail on the second
                                // dataset, releasing both private handles.
                                config["ReportExport:Jobs:Spool:MaxReportBytes"]=firstBytes.ToString(System.Globalization.CultureInfo.InvariantCulture);
                                await Assert.ThrowsAsync<ServiceExeption>(()=>capture.Capture(wideSaved.Guid,savedLayout.RevisionGuid,null));
                                Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                                // Empty datasets remain valid, with zero disk payload.
                                await using(var noRows=await capture.Capture(wideSaved.Guid,savedLayout.RevisionGuid,
                                    new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))}))
                                {
                                    Assert.Equal(2,noRows.Datasets.Count);
                                    Assert.All(noRows.Datasets,d=>Assert.Equal(0L,d.Rows.Rows));
                                    Assert.Equal(0L,noRows.Bytes);
                                }
                                Assert.Empty(Directory.GetFileSystemEntries(multiSpoolRoot));
                            }
                            finally
                            {
                                config["Report:EnableIndependentStreaming"]="false";
                                config["ReportExport:Jobs:Spool:Enabled"]="false";
                                config["ReportExport:Jobs:Spool:Root"]=null;
                                config["ReportExport:Jobs:Spool:MaxReportBytes"]=null;
                                Directory.Delete(multiSpoolRoot,true);
                            }
                        }
                        finally{config["Report:EnableIndependentLayoutExport"]="false";}
                        var changed=await layoutRuntime.Preview(wideSaved.Guid,
                            new[]{new ReportParameterInput(rightDecimal.Id,new("value",new[]{"0.1"}))});
                        Assert.Equal(new[]{"1283.36","1283.36","104"},Assert.Single(changed.Tables[0].Groups).Cells.Select(cell=>cell.Value));
                        var empty=await layoutRuntime.Preview(wideSaved.Guid,
                            new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                        Assert.All(empty.Preview.Datasets,d=>{Assert.Empty(d.Rows);Assert.False(d.HasMore);});
                        Assert.Empty(empty.Tables[0].Groups);
                        Assert.Equal(new string?[]{null,null,"0"},empty.Tables[1].Cells.Select(cell=>cell.Value));
                        grants[1].IsDelete=true;await db.SaveChangesAsync();
                        try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));}
                        finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                    }
                    finally{config["Report:EnableTableFooterDatasetTotals"]="false";}
                    await using(var freshLayoutDb=new ApplicationDbContext(options,new AuthService(accessor)))
                    {
                        var freshLayout=await freshLayoutDb.IndependentReportLayout.AsNoTracking().SingleAsync(r=>r.ReportDesignGuid==wideSaved.Guid);
                        Assert.Equal(savedLayout.RevisionGuid,freshLayout.RevisionGuid);
                        Assert.Equal(64,freshLayout.SourceStamp.Length);
                        Assert.Equal(JsonSerializer.Serialize(savedLayout.Document,new JsonSerializerOptions(JsonSerializerDefaults.Web)),freshLayout.DocumentJson);
                    }
                    var reopenedLayout=await layoutStore.Open(wideSaved.Guid,null);
                    Assert.NotNull(reopenedLayout);Assert.Equal(savedLayout.RevisionGuid,reopenedLayout!.RevisionGuid);
                    Assert.Equal(JsonSerializer.Serialize(savedLayout.Document),JsonSerializer.Serialize(reopenedLayout.Document));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,null,layoutDocument,null));
                    var replacementLayout=await layoutStore.Save(wideSaved.Guid,savedLayout.RevisionGuid,layoutDocument with{
                        Tables=layoutDocument.Tables.Select(t=>t with{Table=t.Table with{RepeatHeader=false}}).ToArray()},null);
                    Assert.NotEqual(savedLayout.RevisionGuid,replacementLayout.RevisionGuid);
                    Assert.All(replacementLayout.Document.Tables,t=>Assert.False(t.Table.RepeatHeader));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,savedLayout.RevisionGuid,layoutDocument,null));
                    Assert.Equal(replacementLayout.RevisionGuid,(await layoutStore.Open(wideSaved.Guid,null))!.RevisionGuid);
                    var storedLayout=await db.IndependentReportLayout.AsNoTracking().SingleAsync(r=>r.ReportDesignGuid==wideSaved.Guid);
                    // Prove the relational concurrency token also rejects a race after reading.
                    await using(var firstWriter=new ApplicationDbContext(options,new AuthService(accessor)))
                    await using(var staleWriter=new ApplicationDbContext(options,new AuthService(accessor)))
                    {
                        var firstRow=await firstWriter.IndependentReportLayout.SingleAsync(r=>r.ReportDesignGuid==wideSaved.Guid);
                        var staleRow=await staleWriter.IndependentReportLayout.SingleAsync(r=>r.ReportDesignGuid==wideSaved.Guid);
                        var raceRevision=Guid.NewGuid();
                        firstRow.RevisionGuid=raceRevision;await firstWriter.SaveChangesAsync();
                        staleRow.RevisionGuid=Guid.NewGuid();
                        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(()=>staleWriter.SaveChangesAsync());
                        // Restore the fixture revision for the remaining scoped checks.
                        firstRow.RevisionGuid=replacementLayout.RevisionGuid;await firstWriter.SaveChangesAsync();
                    }
                    await Assert.ThrowsAsync<SqlException>(()=>source.ExecuteAsync("""
                        INSERT dbo.IndependentReportLayout(GUID,Created,ReportDesignGuid,RevisionGuid,SourceStamp,DocumentJson)
                        VALUES(NEWID(),SYSUTCDATETIME(),@report,NEWID(),@stamp,@json)
                        """,new{report=wideSaved.Guid,stamp=storedLayout.SourceStamp,json=storedLayout.DocumentJson}));

                    await source.ExecuteAsync("UPDATE dbo.IndependentReportLayout SET SourceStamp=@stamp WHERE GUID=@id",new{stamp=new string('0',64),id=storedLayout.GUID});
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));}
                    finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportLayout SET SourceStamp=@stamp WHERE GUID=@id",new{stamp=storedLayout.SourceStamp,id=storedLayout.GUID});}
                    await source.ExecuteAsync("UPDATE dbo.IndependentReportLayout SET DocumentJson=N'{}' WHERE GUID=@id",new{id=storedLayout.GUID});
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));}
                    finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportLayout SET DocumentJson=@json WHERE GUID=@id",new{json=storedLayout.DocumentJson,id=storedLayout.GUID});}
                    config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));}
                    finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                    accessor.HttpContext!.Request.Headers["UserRole"]="102";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,replacementLayout.RevisionGuid,layoutDocument,null));}
                    finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                    grants[1].IsDelete=true;await db.SaveChangesAsync();
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));}
                    finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                    using(var layoutCanceled=new CancellationTokenSource())
                    {
                        layoutCanceled.Cancel();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>layoutStore.Open(wideSaved.Guid,null,layoutCanceled.Token));
                    }
                    var clearedLayout=await layoutStore.Save(wideSaved.Guid,replacementLayout.RevisionGuid,
                        new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>()),null);
                    Assert.Empty((await layoutStore.Open(wideSaved.Guid,null))!.Document.Tables);
                    Assert.Equal(clearedLayout.RevisionGuid,(await layoutStore.Open(wideSaved.Guid,null))!.RevisionGuid);
                    var emptyLayoutPreview=await layoutRuntime.Preview(wideSaved.Guid,null);
                    Assert.Equal(clearedLayout.RevisionGuid,emptyLayoutPreview.RevisionGuid);Assert.Empty(emptyLayoutPreview.Tables);
                    // Visible-row totals do not require the complete-data gate and must match exactly the returned rows.
                    var visibleDocument=new IndependentLayoutDocument(1,new[]{
                        layoutDocument.Tables[0] with{Footer=null,Grouping=null},
                        layoutDocument.Tables[1] with{Footer=layoutDocument.Tables[1].Footer! with{Scope="visibleRows"}}
                    });
                    var visibleLayout=await layoutStore.Save(wideSaved.Guid,clearedLayout.RevisionGuid,visibleDocument,null);
                    var visiblePreview=await layoutRuntime.Preview(wideSaved.Guid,null);
                    Assert.Equal(visibleLayout.RevisionGuid,visiblePreview.RevisionGuid);
                    Assert.Empty(visiblePreview.Tables[0].Cells);Assert.Empty(visiblePreview.Tables[0].Groups);
                    Assert.Equal(new[]{"100","1234","100"},visiblePreview.Tables[1].Cells.Select(cell=>cell.Value));
                    Assert.All(visiblePreview.Preview.Datasets,d=>{Assert.Equal(100,d.Rows.Count);Assert.True(d.HasMore);});
                    // RPT-36E.1: complete authorized export input, never a public full-row response.
                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.CaptureExport(wideSaved.Guid,visibleLayout.RevisionGuid,null));
                    config["Report:EnableIndependentLayoutExport"]="true";
                    try
                    {
                        // Export also requires the existing complete-read gate.
                        await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.CaptureExport(wideSaved.Guid,visibleLayout.RevisionGuid,null));
                        config["Report:EnableTableFooterDatasetTotals"]="true";
                        await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.CaptureExport(wideSaved.Guid,Guid.NewGuid(),null));
                        var snapshot=await layoutRuntime.CaptureExport(wideSaved.Guid,visibleLayout.RevisionGuid,null);
                        Assert.Equal(wideSaved.Guid,snapshot.ReportGuid);
                        Assert.Equal(visibleLayout.RevisionGuid,snapshot.RevisionGuid);
                        Assert.Equal(wideSaved.Schemas.Select(x=>x.DatasetGuid),snapshot.Datasets.Select(x=>x.DatasetGuid));
                        Assert.All(snapshot.Datasets,d=>{
                            Assert.Equal(104,d.Rows.Count);
                            Assert.Equal(100,d.PreviewSampleRowCount);
                            Assert.All(d.Rows,r=>Assert.Equal(d.Columns.Count,r.Count));
                        });
                        var visibleExport=Assert.Single(snapshot.Datasets.Where(d=>d.Table?.Footer?.Scope=="visibleRows"));
                        Assert.Equal(new[]{"100","1234","100"},visibleExport.Table!.Cells.Select(c=>c.Value));
                        // Header-only projection can omit a field and must export only that selected column.
                        var exportHeaderOnlyTable=visibleDocument.Tables[0];
                        var leaf=exportHeaderOnlyTable.Table.Columns[^1];
                        var projected=exportHeaderOnlyTable with{Table=exportHeaderOnlyTable.Table with{
                            Columns=new[]{leaf},
                            Headers=exportHeaderOnlyTable.Table.Headers.Where(h=>h.ColumnGuid==leaf.ColumnGuid).ToArray()
                        }};
                        var projectedLayout=await layoutStore.Save(wideSaved.Guid,visibleLayout.RevisionGuid,
                            new(1,new[]{projected,visibleDocument.Tables[1]}),null);
                        visibleLayout=projectedLayout;
                        var projectedExport=await layoutRuntime.CaptureExport(wideSaved.Guid,projectedLayout.RevisionGuid,null);
                        var projectedDataset=Assert.Single(projectedExport.Datasets.Where(d=>d.DatasetGuid==exportHeaderOnlyTable.Table.DatasetGuid));
                        Assert.Equal(leaf.Field.Ordinal,Assert.Single(projectedDataset.Columns).Ordinal);
                        Assert.All(projectedDataset.Rows,row=>Assert.Single(row));
                        grants[1].IsDelete=true;await db.SaveChangesAsync();
                        try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.CaptureExport(wideSaved.Guid,projectedLayout.RevisionGuid,null));}
                        finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                        // Print settings share the layout concurrency token without allowing table-only saves to clear them.
                        var printSettings=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait",BodySizePt=12};
                        config["Report:EnableIndependentPrintSettings"]="false";
                        await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePrintSettings(wideSaved.Guid,visibleLayout.RevisionGuid,printSettings,null));
                        var registry=new PrintFontFixtureRegistry();
                        var printFonts=new IndependentReportFontPdfService(registry,null!,null!);
                        var printApi=new IndependentPrintSettingsHandler(layoutStore,registry,printFonts,config);
                        await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(new IndependentPrintFontListQuery(wideSaved.Guid),default));
                        config["Report:EnableIndependentPrintSettings"]="true";
                        try
                        {
                            var listed=Assert.Single((await printApi.Handle(new IndependentPrintFontListQuery(wideSaved.Guid),default)).Fonts);
                            Assert.Equal(registry.Default().Descriptor,listed);
                            // Disabled custom fonts must not depend on custom-font infrastructure.
                            var unavailableCustom=new PrintFontReference(CustomPrintFontContract.FamilyId(Guid.NewGuid()),new string('a',64));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(
                                new IndependentPrintFontPreviewQuery(wideSaved.Guid,unavailableCustom),default));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>printFonts.ResolveAsync(unavailableCustom));
                            var selectedFont=await printApi.Handle(new IndependentPrintFontPreviewQuery(wideSaved.Guid,listed.Reference),default);
                            Assert.Equal(listed.Reference,selectedFont.Reference);
                            Assert.Equal("woff2",selectedFont.RegularFormat);
                            Assert.Equal(registry.Default().Font.RegularBase64,selectedFont.RegularBase64);
                            Assert.Equal(registry.Default().Font.BoldBase64,selectedFont.BoldBase64);
                            await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(
                                new IndependentPrintFontPreviewQuery(wideSaved.Guid,new("vazirmatn",new string('0',64))),default));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(
                                new IndependentPrintFontListQuery(Guid.NewGuid()),default));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(
                                new IndependentPrintFontPreviewQuery(Guid.NewGuid(),listed.Reference),default));
                            grants[1].IsDelete=true;await db.SaveChangesAsync();
                            try
                            {
                                await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(new IndependentPrintFontListQuery(wideSaved.Guid),default));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>printApi.Handle(new IndependentPrintFontPreviewQuery(wideSaved.Guid,listed.Reference),default));
                            }
                            finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                            var fixtureRenderer=new PrintPreviewFixtureRenderer();
                            var pdfPreview=new IndependentPrintPdfPreviewHandler(layoutStore,layoutRuntime,
                                new IndependentReportFontPdfService(registry,null!,fixtureRenderer),policy,external,config);
                            var previewRequest=new IndependentPrintPdfPreviewQuery(wideSaved.Guid,visibleLayout.RevisionGuid,
                                printSettings with{Font=listed.Reference});
                            await Assert.ThrowsAsync<ServiceExeption>(()=>pdfPreview.Handle(previewRequest,default));
                            config["Report:EnableIndependentPrintPdfPreview"]="true";
                            config["ReportExport:Pdf:Enabled"]="true";
                            try
                            {
                                var sample=await pdfPreview.Handle(previewRequest,default);
                                Assert.True(sample.SampleOnly);
                                Assert.Equal(visibleLayout.RevisionGuid,sample.RevisionGuid);
                                Assert.Equal("%PDF-fixture",System.Text.Encoding.ASCII.GetString(Convert.FromBase64String(sample.PdfBase64)));
                                Assert.Equal(previewRequest.Settings,fixtureRenderer.Document!.PrintSettings);
                                Assert.All(fixtureRenderer.Document.Datasets,d=>Assert.Equal(100,d.Rows.Count));
                                Assert.Equal(visibleLayout.RevisionGuid,(await layoutStore.Open(wideSaved.Guid,null))!.RevisionGuid);
                                Assert.Null((await layoutStore.Open(wideSaved.Guid,null))!.Document.PrintSettings);
                                await Assert.ThrowsAsync<ServiceExeption>(()=>pdfPreview.Handle(previewRequest with{ExpectedRevisionGuid=Guid.NewGuid()},default));
                                grants[1].IsDelete=true;await db.SaveChangesAsync();
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>pdfPreview.Handle(previewRequest,default));}
                                finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                            }
                            finally
                            {
                                config["Report:EnableIndependentPrintPdfPreview"]="false";
                                config["ReportExport:Pdf:Enabled"]="false";
                            }
                            var beforePrint=visibleLayout;
                            var printSaved=await printApi.Handle(new IndependentPrintSettingsSaveCommand(
                                wideSaved.Guid,beforePrint.RevisionGuid,printSettings),default);
                            Assert.NotEqual(beforePrint.RevisionGuid,printSaved.RevisionGuid);
                            Assert.Equal(beforePrint.Document.Tables.Count,printSaved.Document!.Tables.Count);
                            Assert.Equal(printSettings,(await layoutStore.Open(wideSaved.Guid,null))!.Document.PrintSettings);
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePrintSettings(wideSaved.Guid,beforePrint.RevisionGuid,null,null));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.CaptureExport(wideSaved.Guid,beforePrint.RevisionGuid,null));
                            var tableOnly=await layoutStore.Save(wideSaved.Guid,printSaved.RevisionGuid,
                                new(1,printSaved.Document.Tables),null);
                            Assert.Equal(printSettings,tableOnly.Document.PrintSettings);
                            var printSnapshot=await layoutRuntime.CaptureExport(wideSaved.Guid,tableOnly.RevisionGuid,null);
                            Assert.Equal(printSettings,printSnapshot.PrintSettings);
                            Assert.Equal(printSettings,IndependentReportPdfDocument.Build(printSnapshot).PrintSettings);
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,tableOnly.RevisionGuid,
                                tableOnly.Document with{PrintSettings=printSettings with{BodySizePt=13}},null));
                            // RPT-37g: independent pivot metadata shares layout CAS without replacing tables or print settings.
                            var persistedSchema=wideSaved.Schemas.Single(s=>s.DatasetGuid==wideQuery.DatasetGuid);
                            var persistedRow=TableLayoutField.From(persistedSchema.Columns[0]);
                            var persistedColumn=TableLayoutField.From(persistedSchema.Columns[^1]);
                            var persistedCount=new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows");
                            var persistedSum=new ReportPivotMeasure(Guid.NewGuid(),"جمع","sum",persistedColumn);
                            var persistedFormula=new ReportPivotMeasure(Guid.NewGuid(),"نسبت","formula",
                                Formula:new("divide",Left:new("measure",MeasureGuid:persistedSum.MeasureGuid),
                                    Right:new("measure",MeasureGuid:persistedCount.MeasureGuid)));
                            var persistedPivot=new ReportAdvancedPivotDefinition(2,persistedSchema.DatasetGuid,
                                new[]{persistedRow},new[]{persistedColumn},new[]{persistedCount,persistedSum,persistedFormula})
                                {RowSubtotals=true,ColumnSubtotals=true};
                            config["Report:EnableIndependentPivotPreview"]="false";
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePivots(wideSaved.Guid,tableOnly.RevisionGuid,new[]{persistedPivot},null));
                            config["Report:EnableIndependentPivotPreview"]="true";
                            try
                            {
                                var pivotSaved=await layoutStore.SavePivots(wideSaved.Guid,tableOnly.RevisionGuid,new[]{persistedPivot},null);
                                Assert.NotEqual(tableOnly.RevisionGuid,pivotSaved.RevisionGuid);
                                Assert.Equal(printSettings,pivotSaved.Document.PrintSettings);
                                Assert.Equal(tableOnly.Document.Tables.Count,pivotSaved.Document.Tables.Count);
                                var reopenedPivot=(await layoutStore.Open(wideSaved.Guid,null))!;
                                Assert.Equal(pivotSaved.RevisionGuid,reopenedPivot.RevisionGuid);
                                var savedPivot=Assert.Single(reopenedPivot.Document.Pivots!);
                                Assert.Equal(persistedPivot.DatasetGuid,savedPivot.DatasetGuid);
                                Assert.True(savedPivot.RowSubtotals);Assert.True(savedPivot.ColumnSubtotals);
                                Assert.Equal(persistedPivot.RowDimensions.ToArray(),savedPivot.RowDimensions.ToArray());
                                Assert.Equal(persistedPivot.ColumnDimensions.ToArray(),savedPivot.ColumnDimensions.ToArray());
                                Assert.Equal(persistedPivot.Measures.ToArray(),savedPivot.Measures.ToArray());
                                var runtimeHandler=new IndependentReportLayoutHandler(layoutStore,layoutRuntime);
                                var request=new IndependentSavedPivotPreviewQuery(wideSaved.Guid,pivotSaved.RevisionGuid,persistedSchema.DatasetGuid);
                                var executed=await runtimeHandler.Handle(request,default);
                                Assert.Equal(wideSaved.Guid,executed.ReportGuid);
                                Assert.Equal(pivotSaved.RevisionGuid,executed.RevisionGuid);
                                Assert.Equal(persistedSchema.DatasetGuid,executed.Result.DatasetGuid);
                                Assert.Equal(104,executed.Result.SourceRows);
                                Assert.Equal(new[]{"104","1283.36","12.34"},executed.Result.GrandTotals.ToArray());
                                var filteredSaved=await runtimeHandler.Handle(request with{
                                    Inputs=new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))}},default);
                                Assert.Equal(0,filteredSaved.Result.SourceRows);
                                Assert.Empty(filteredSaved.Result.Rows);Assert.Empty(filteredSaved.Result.Columns);
                                Assert.Equal(new string?[]{"0",null,null},filteredSaved.Result.GrandTotals.ToArray());
                                Assert.Equal(executed.Result.GrandTotals.ToArray(),Assert.Single(Assert.Single(executed.Result.Rows).Cells).ToArray());
                                await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request with{ExpectedRevisionGuid=tableOnly.RevisionGuid},default));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request with{ExpectedRevisionGuid=Guid.Empty},default));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request with{DatasetGuid=Guid.NewGuid()},default));
                                config["Report:EnableTableFooterDatasetTotals"]="false";
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request,default));}
                                finally{config["Report:EnableTableFooterDatasetTotals"]="true";}
                                config["Report:EnableIndependentPivotPreview"]="false";
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request,default));}
                                finally{config["Report:EnableIndependentPivotPreview"]="true";}
                                grants[1].IsDelete=true;await db.SaveChangesAsync();
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request,default));}
                                finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}

                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePivots(wideSaved.Guid,tableOnly.RevisionGuid,Array.Empty<ReportAdvancedPivotDefinition>(),null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePivots(wideSaved.Guid,pivotSaved.RevisionGuid,new[]{persistedPivot,persistedPivot},null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePivots(wideSaved.Guid,pivotSaved.RevisionGuid,new[]{persistedPivot with{DatasetGuid=Guid.NewGuid()}},null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,pivotSaved.RevisionGuid,
                                    new IndependentLayoutDocument(1,pivotSaved.Document.Tables){Pivots=Array.Empty<ReportAdvancedPivotDefinition>()},null));
                                var preserved=await layoutStore.Save(wideSaved.Guid,pivotSaved.RevisionGuid,new(1,pivotSaved.Document.Tables),null);
                                Assert.Equal(persistedFormula,Assert.Single(preserved.Document.Pivots!).Measures[^1]);
                                Assert.Equal(printSettings,preserved.Document.PrintSettings);
                                visibleLayout=await layoutStore.SavePrintSettings(wideSaved.Guid,preserved.RevisionGuid,null,null);
                                Assert.Equal(persistedFormula,Assert.Single(visibleLayout.Document.Pivots!).Measures[^1]);
                                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                                try
                                {
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SavePivots(wideSaved.Guid,visibleLayout.RevisionGuid,Array.Empty<ReportAdvancedPivotDefinition>(),null));
                                    await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request with{ExpectedRevisionGuid=visibleLayout.RevisionGuid},default));
                                }
                                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                                visibleLayout=await layoutStore.SavePivots(wideSaved.Guid,visibleLayout.RevisionGuid,Array.Empty<ReportAdvancedPivotDefinition>(),null);
                                Assert.Null(visibleLayout.Document.Pivots);
                                await Assert.ThrowsAsync<ServiceExeption>(()=>runtimeHandler.Handle(request with{ExpectedRevisionGuid=visibleLayout.RevisionGuid},default));
                                Assert.Null((await layoutStore.Open(wideSaved.Guid,null))!.Document.Pivots);
                            }
                            finally{config["Report:EnableIndependentPivotPreview"]="false";}
                            Assert.Null(visibleLayout.Document.PrintSettings);
                            Assert.Null((await layoutStore.Open(wideSaved.Guid,null))!.Document.PrintSettings);
                        }
                        finally{config["Report:EnableIndependentPrintSettings"]="false";}
                    }
                    finally
                    {
                        config["Report:EnableIndependentLayoutExport"]="false";
                        config["Report:EnableTableFooterDatasetTotals"]="false";
                    }
                    await layoutStore.Save(wideSaved.Guid,visibleLayout.RevisionGuid,new(1,Array.Empty<IndependentTableDesign>()),null);
                    Assert.Equal(1,await db.IndependentReportLayout.CountAsync(r=>r.ReportDesignGuid==wideSaved.Guid));
                    Assert.Equal(widePreview.Datasets.SelectMany(d=>d.Rows).SelectMany(row=>row),
                        (await independentPreview.Preview(wideSaved.Guid,null)).Datasets.SelectMany(d=>d.Rows).SelectMany(row=>row));
                }
                finally{config["Report:EnableIndependentTableLayouts"]="false";}
                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Open(wideSaved.Guid,null));

                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters));
                config["Report:EnableTableFooterDatasetTotals"]="true";
                try
                {
                    var totals=await independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters);
                    Assert.Equal(wideSaved.Guid,totals.Guid);
                    Assert.Equal(wideFooters.Select(r=>r.Table.TableGuid),totals.Tables.Select(t=>t.TableGuid));
                    Assert.Equal(new[]{wideJoin.DatasetGuid,wideQuery.DatasetGuid},totals.Tables.Select(t=>t.DatasetGuid));
                    Assert.Equal(new string?[]{"1283.36",null,"104"},totals.Tables[0].Cells.Select(cell=>cell.Value));
                    Assert.Equal(new[]{"104","1283.36","104"},totals.Tables[1].Cells.Select(cell=>cell.Value));

                    // RPT-38d: real authorized query, actual bound defaults, full-snapshot aggregates and capped row results.
                    var exprSchema=wideSaved.Schemas.Single(s=>s.DatasetGuid==wideQuery.DatasetGuid);
                    var exprField=TableLayoutField.From(exprSchema.Columns[^1]);
                    var exprCount=new LayoutExpressionBinding(Guid.NewGuid(),"aggregate",Operation:"countRows");
                    var exprSum=new LayoutExpressionBinding(Guid.NewGuid(),"aggregate",exprField,Operation:"sum");
                    var exprParam=new LayoutExpressionBinding(Guid.NewGuid(),"parameter",ParameterId:sharedDecimal.Id);
                    var exprRow=new LayoutExpressionBinding(Guid.NewGuid(),"field",exprField);
                    LayoutExpression ExprRef(LayoutExpressionBinding b)=>new("reference",ReferenceGuid:b.SymbolGuid);
                    LayoutExpressionDefinition ExprCell(string type,LayoutExpression expression)=>new(Guid.NewGuid(),"محاسبه",type,expression);
                    var exprProgram=new LayoutExpressionProgram(1,exprSchema.DatasetGuid,"dataset",new[]{exprCount,exprSum,exprParam},new[]{
                        ExprCell("number",ExprRef(exprCount)),ExprCell("number",ExprRef(exprSum)),ExprCell("number",ExprRef(exprParam))});
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewExpressions(wideSaved.Guid,exprProgram,null));
                    config["Report:EnableIndependentLayoutExpressions"]="true";
                    try
                    {
                        var expr=await independentPreview.PreviewExpressions(wideSaved.Guid,exprProgram,null);
                        Assert.Equal(wideSaved.Guid,expr.ReportGuid);Assert.Equal(exprSchema.DatasetGuid,expr.DatasetGuid);
                        Assert.True(expr.Complete);Assert.Equal(104,expr.RowsRead);Assert.True(expr.HasMore);
                        Assert.Empty(expr.Rows);Assert.Equal(new[]{"104","1283.36","0.1"},expr.Values.Select(v=>v.Value));
                        var rowProgram=exprProgram with{Scope="row",Bindings=new[]{exprRow,exprCount,exprParam},
                            Definitions=new[]{
                                ExprCell("number",new("subtract",Left:ExprRef(exprRow),Right:ExprRef(exprParam))),
                                ExprCell("text",new("concat",Left:new("literal",LiteralType:"text",Literal:"تعداد: "),
                                    Right:new("toText",Left:ExprRef(exprCount))))}};
                        var rowExpr=await independentPreview.PreviewExpressions(wideSaved.Guid,rowProgram,null);
                        Assert.True(rowExpr.Complete);Assert.Equal(104,rowExpr.RowsRead);Assert.Equal(100,rowExpr.Rows.Count);
                        Assert.Empty(rowExpr.Values);
                        Assert.All(rowExpr.Rows,r=>Assert.Equal(new[]{"12.24","تعداد: 104"},r.Select(v=>v.Value)));
                        var sampleProgram=rowProgram with{Bindings=new[]{exprRow,exprParam},Definitions=new[]{rowProgram.Definitions[0]}};
                        var sampleExpr=await independentPreview.PreviewExpressions(wideSaved.Guid,sampleProgram,null);
                        Assert.False(sampleExpr.Complete);Assert.True(sampleExpr.HasMore);Assert.Equal(100,sampleExpr.RowsRead);
                        Assert.All(sampleExpr.Rows,r=>Assert.Equal("12.24",Assert.Single(r).Value));
                        var filteredExpr=await independentPreview.PreviewExpressions(wideSaved.Guid,exprProgram,
                            new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                        Assert.True(filteredExpr.Complete);Assert.Equal(0,filteredExpr.RowsRead);Assert.False(filteredExpr.HasMore);
                        Assert.Equal(new string?[]{"0",null,"13"},filteredExpr.Values.Select(v=>v.Value));
                        await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewExpressions(wideSaved.Guid,
                            rowProgram with{Bindings=new[]{exprRow with{Field=exprField with{Ordinal=99}},exprCount,exprParam}},null));
                        // RPT-38e: the saved program is revision-owned and survives edits to other sections.
                        config["Report:EnableIndependentTableLayouts"]="true";
                        config["Report:EnableIndependentPrintSettings"]="true";
                        config["Report:EnableIndependentPivotPreview"]="true";
                        try
                        {
                            var original=(await layoutStore.Open(wideSaved.Guid,null))!;
                            Assert.Null(original.Document.Expressions);
                            var expressionApi=new IndependentExpressionHandler(independentStore,layoutStore,independentPreview,layoutRuntime,policy,external,config);
                            var catalogRequest=new IndependentExpressionCatalogQuery(wideSaved.Guid,exprSchema.DatasetGuid,"row");
                            var expressionCatalog=await expressionApi.Handle(catalogRequest,default);
                            Assert.Equal(wideSaved.Guid,expressionCatalog.ReportGuid);
                            Assert.Equal(exprSchema.Columns.Select(c=>c.Label),expressionCatalog.Fields.Select(c=>c.Label));
                            Assert.Equal("number",expressionCatalog.Fields[^1].ValueType);
                            Assert.Contains("sum",expressionCatalog.Fields[^1].Aggregates);
                            Assert.Contains(expressionCatalog.Parameters,p=>p.ParameterId==sharedDecimal.Id&&p.ValueType=="number");
                            Assert.Contains(expressionCatalog.Functions,f=>f.Kind=="concat"&&f.ResultType=="text");
                            Assert.Contains(expressionCatalog.Functions,f=>f.Kind=="if"&&f.Operands.Count==3);
                            var datasetCatalog=await expressionApi.Handle(catalogRequest with{Scope="dataset"},default);
                            Assert.All(datasetCatalog.Fields,f=>Assert.Null(f.ValueType));
                            var validated=await expressionApi.Handle(new IndependentExpressionValidateQuery(wideSaved.Guid,exprProgram),default);
                            Assert.True(validated.RequiresComplete);
                            Assert.Equal(exprProgram.Definitions.Select(c=>c.CellGuid),validated.Program.Definitions.Select(c=>c.CellGuid));
                            Assert.Equal(3,validated.Symbols.Count);
                            await Assert.ThrowsAsync<ServiceExeption>(()=>expressionApi.Handle(catalogRequest with{DatasetGuid=Guid.NewGuid()},default));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>expressionApi.Handle(new IndependentExpressionValidateQuery(wideSaved.Guid,
                                exprProgram with{Definitions=new[]{ExprCell("number",new("reference",ReferenceGuid:Guid.NewGuid()))}}),default));
                            var draftApi=await expressionApi.Handle(new IndependentExpressionPreviewQuery(wideSaved.Guid,exprProgram),default);
                            Assert.Equal(new[]{"104","1283.36","0.1"},draftApi.Values.Select(v=>v.Value));
                            Assert.Null((await layoutStore.Open(wideSaved.Guid,null))!.Document.Expressions);

                            config["Report:EnableIndependentLayoutExpressions"]="false";
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveExpressions(wideSaved.Guid,original.RevisionGuid,new[]{exprProgram,rowProgram},null));
                            config["Report:EnableIndependentLayoutExpressions"]="true";
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveExpressions(wideSaved.Guid,Guid.NewGuid(),new[]{exprProgram},null));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveExpressions(wideSaved.Guid,original.RevisionGuid,new[]{exprProgram,exprProgram},null));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,original.RevisionGuid,
                                original.Document with{Expressions=new[]{exprProgram}},null));
                            var formatCondition=ExprCell("boolean",new("gt",Left:ExprRef(exprRow),Right:ExprRef(exprParam)));
                            var formattedProgram=rowProgram with{Definitions=rowProgram.Definitions.Append(formatCondition).ToArray()};
                            formattedProgram=formattedProgram with{Definitions=formattedProgram.Definitions.Select((d,i)=>i==0?
                                d with{ConditionalFormat=new(formatCondition.CellGuid,"warning")}:d).ToArray()};
                            var formattedSave=await expressionApi.Handle(new IndependentExpressionSaveCommand(wideSaved.Guid,original.RevisionGuid,
                                new[]{exprProgram,formattedProgram}),default);
                            var formattedPreview=await layoutRuntime.Preview(wideSaved.Guid,null);
                            var formattedRows=formattedPreview.Expressions!.Single(p=>p.Scope=="row");
                            Assert.Equal(formattedProgram.Definitions[0].ConditionalFormat,formattedRows.Columns.Single(c=>c.CellGuid==formattedProgram.Definitions[0].CellGuid).ConditionalFormat);
                            Assert.All(formattedRows.Rows,r=>Assert.Equal("true",r.Single(c=>c.CellGuid==formatCondition.CellGuid).Value));
                            var expressionSpoolRoot=Directory.CreateTempSubdirectory("report-expression-spool-").FullName;
                            config["Report:EnableIndependentLayoutExport"]="true";
                            config["Report:EnableIndependentStreaming"]="true";
                            config["ReportExport:Jobs:Spool:Enabled"]="true";
                            config["ReportExport:Jobs:Spool:Root"]=expressionSpoolRoot;
                            try
                            {
                                var completeExport=await layoutRuntime.CaptureExport(wideSaved.Guid,formattedSave.RevisionGuid,null);
                                var computedRows=Assert.Single(completeExport.Datasets.Where(d=>d.Calculated&&d.Rows.Count==104));
                                Assert.All(computedRows.Rows,row=>Assert.Equal(new[]{"12.24","تعداد: 104","true"},row));
                                var computedSummary=Assert.Single(completeExport.Datasets.Where(d=>d.Calculated&&d.Rows.Count==1));
                                Assert.Equal(new[]{"104","1283.36","0.1"},Assert.Single(computedSummary.Rows));
                                Assert.Equal("warning",IndependentExpressionExportPresentation.Tone(computedRows.ToneRules,computedRows.Rows[0],0));
                                var print=IndependentPrintPdfPreview.Build(formattedPreview,null);
                                Assert.Contains(print.Datasets,d=>d.ToneRules?.Count==1&&d.Rows.Count==100);
                                var streamingSource=new IndependentReportStreamingSource(independentStore,layoutStore,
                                    independentResolver,designs,composedDesigns,policy,external,config,lookup,queryLookup);
                                var capture=new IndependentReportSpoolCapture(streamingSource,new IndependentExportRowSpoolStorage(config),config);
                                await using var computedSpool=await capture.Capture(wideSaved.Guid,formattedSave.RevisionGuid,null);
                                Assert.Equal(4,computedSpool.Datasets.Count);
                                var spoolRows=Assert.Single(computedSpool.Datasets.Where(d=>d.Dataset.Calculated&&d.Rows.Rows==104));
                                Assert.Equal(exprSchema.DatasetGuid,spoolRows.Dataset.SourceDatasetGuid);
                                Assert.Equal("row",spoolRows.Dataset.ExpressionScope);
                                Assert.Equal(104L,await spoolRows.Rows.Replay((row,_)=>{
                                    Assert.Equal(new[]{"12.24","تعداد: 104","true"},row);
                                    Assert.Equal("warning",IndependentExpressionExportPresentation.Tone(spoolRows.Dataset.ToneRules,row,0));
                                    return ValueTask.CompletedTask;
                                }));
                                var spoolSummary=Assert.Single(computedSpool.Datasets.Where(d=>d.Dataset.Calculated&&d.Rows.Rows==1));
                                Assert.Equal(exprSchema.DatasetGuid,spoolSummary.Dataset.SourceDatasetGuid);
                                Assert.Equal("dataset",spoolSummary.Dataset.ExpressionScope);
                                Assert.Equal(1L,await spoolSummary.Rows.Replay((row,_)=>{
                                    Assert.Equal(new[]{"104","1283.36","0.1"},row);
                                    return ValueTask.CompletedTask;
                                }));
                            }
                            finally
                            {
                                config["Report:EnableIndependentLayoutExport"]="false";
                                config["Report:EnableIndependentStreaming"]="false";
                                config["ReportExport:Jobs:Spool:Enabled"]="false";
                                config["ReportExport:Jobs:Spool:Root"]=null;
                                Directory.Delete(expressionSpoolRoot,true);
                            }
                            var apiSaved=await expressionApi.Handle(new IndependentExpressionSaveCommand(wideSaved.Guid,formattedSave.RevisionGuid,new[]{exprProgram,rowProgram}),default);
                            var exprSaved=(await layoutStore.Open(wideSaved.Guid,null))!;
                            Assert.Equal(exprSaved.RevisionGuid,apiSaved.RevisionGuid);
                            Assert.NotEqual(original.RevisionGuid,exprSaved.RevisionGuid);
                            Assert.Equal(2,exprSaved.Document.Expressions!.Count);
                            var exprReopened=(await layoutStore.Open(wideSaved.Guid,null))!;
                            Assert.Equal(exprSaved.RevisionGuid,exprReopened.RevisionGuid);
                            Assert.Equal(exprProgram.Definitions.Select(c=>c.CellGuid),exprReopened.Document.Expressions![0].Definitions.Select(c=>c.CellGuid));
                            var savedExpr=await expressionApi.Handle(new IndependentSavedExpressionPreviewQuery(wideSaved.Guid,exprSaved.RevisionGuid,exprSchema.DatasetGuid,"dataset"),default);
                            Assert.Equal(exprSaved.RevisionGuid,savedExpr.RevisionGuid);
                            Assert.Equal(new[]{"104","1283.36","0.1"},savedExpr.Result.Values.Select(c=>c.Value));
                            var savedRows=await layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,exprSaved.RevisionGuid,exprSchema.DatasetGuid,"row",null);
                            Assert.Equal(100,savedRows.Result.Rows.Count);
                            Assert.All(savedRows.Result.Rows,r=>Assert.Equal(new[]{"12.24","تعداد: 104"},r.Select(c=>c.Value)));

                            // RPT-38k: ordinary saved layout preview includes presentation-only
                            // expressions, computed on the same authorized dataset snapshot.
                            var renderedExpressions=await layoutRuntime.Preview(wideSaved.Guid,null);
                            Assert.Equal(exprSaved.RevisionGuid,renderedExpressions.RevisionGuid);
                            Assert.Equal(2,renderedExpressions.Expressions!.Count);
                            var renderedRows=renderedExpressions.Expressions!.Single(p=>p.Scope=="row");
                            var renderedDataset=renderedExpressions.Expressions!.Single(p=>p.Scope=="dataset");
                            Assert.Equal(exprSchema.DatasetGuid,renderedRows.DatasetGuid);
                            Assert.Equal(rowProgram.Definitions.Select(d=>d.CellGuid),renderedRows.Columns.Select(d=>d.CellGuid));
                            Assert.Equal(rowProgram.Definitions.Select(d=>d.Label),renderedRows.Columns.Select(d=>d.Label));
                            Assert.Equal(rowProgram.Definitions.Select(d=>d.ValueType),renderedRows.Columns.Select(d=>d.ValueType));
                            Assert.True(renderedRows.Complete);Assert.True(renderedRows.HasMore);Assert.Equal(104,renderedRows.RowsRead);
                            Assert.Equal(renderedExpressions.Preview.Datasets.Single(d=>d.DatasetGuid==exprSchema.DatasetGuid).Rows.Count,renderedRows.Rows.Count);
                            Assert.All(renderedRows.Rows,r=>Assert.Equal(new[]{"12.24","تعداد: 104"},r.Select(v=>v.Value)));
                            Assert.Empty(renderedRows.Values);
                            Assert.True(renderedDataset.Complete);Assert.Empty(renderedDataset.Rows);
                            Assert.Equal(new[]{"104","1283.36","0.1"},renderedDataset.Values.Select(v=>v.Value));
                            var renderedFiltered=await layoutRuntime.Preview(wideSaved.Guid,
                                new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                            Assert.Empty(renderedFiltered.Expressions!.Single(p=>p.Scope=="row").Rows);
                            Assert.Equal(new string?[]{"0",null,"13"},renderedFiltered.Expressions!.Single(p=>p.Scope=="dataset").Values.Select(v=>v.Value));
                            var presentationJson=JsonSerializer.Serialize(renderedExpressions.Expressions,new JsonSerializerOptions(JsonSerializerDefaults.Web));
                            Assert.DoesNotContain("\"bindings\"",presentationJson);
                            Assert.DoesNotContain("\"referenceGuid\"",presentationJson);
                            Assert.DoesNotContain("\"parameterId\"",presentationJson);
                            config["Report:EnableIndependentLayoutExpressions"]="false";
                            try
                            {
                                var legacyLayout=await layoutRuntime.Preview(wideSaved.Guid,null);
                                Assert.Null(legacyLayout.Expressions);
                                Assert.Equal(exprSaved.RevisionGuid,legacyLayout.RevisionGuid);
                                Assert.Equal(renderedExpressions.Tables.Select(t=>t.Header.Layout.TableGuid),legacyLayout.Tables.Select(t=>t.Header.Layout.TableGuid));
                            }
                            finally{config["Report:EnableIndependentLayoutExpressions"]="true";}
                            var exprEmpty=await layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,exprSaved.RevisionGuid,exprSchema.DatasetGuid,"dataset",
                                new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                            Assert.Equal(new string?[]{"0",null,"13"},exprEmpty.Result.Values.Select(c=>c.Value));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,original.RevisionGuid,exprSchema.DatasetGuid,"dataset",null));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,exprSaved.RevisionGuid,Guid.NewGuid(),"dataset",null));
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveExpressions(wideSaved.Guid,original.RevisionGuid,Array.Empty<LayoutExpressionProgram>(),null));

                            config["Report:EnableIndependentLayoutExpressions"]="false";
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,exprSaved.RevisionGuid,exprSchema.DatasetGuid,"dataset",null));
                            var exprTable=wideFooters.Single(r=>r.Table.DatasetGuid==exprSchema.DatasetGuid).Table;
                            var editedTables=await layoutStore.Save(wideSaved.Guid,exprSaved.RevisionGuid,
                                new(1,new[]{new IndependentTableDesign(exprTable)}),null);
                            Assert.Equal(2,editedTables.Document.Expressions!.Count);
                            var exprPrint=IndependentPrintSettingsContract.Default with{Paper="A5",Orientation="portrait"};
                            var editedPrint=await layoutStore.SavePrintSettings(wideSaved.Guid,editedTables.RevisionGuid,exprPrint,null);
                            Assert.Equal(exprPrint,editedPrint.Document.PrintSettings);
                            Assert.Equal(2,editedPrint.Document.Expressions!.Count);
                            var exprPivot=new ReportAdvancedPivotDefinition(2,exprSchema.DatasetGuid,
                                new[]{TableLayoutField.From(exprSchema.Columns[0])},new[]{exprField},
                                new[]{new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows")});
                            var editedPivot=await layoutStore.SavePivots(wideSaved.Guid,editedPrint.RevisionGuid,new[]{exprPivot},null);
                            Assert.Equal(2,editedPivot.Document.Expressions!.Count);
                            Assert.Equal(exprTable.TableGuid,Assert.Single(editedPivot.Document.Tables).Table.TableGuid);
                            Assert.Equal(exprPrint,editedPivot.Document.PrintSettings);
                            config["Report:EnableIndependentLayoutExpressions"]="true";
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,exprSaved.RevisionGuid,exprSchema.DatasetGuid,"dataset",null));
                            var afterEdits=await layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,editedPivot.RevisionGuid,exprSchema.DatasetGuid,"dataset",null);
                            Assert.Equal(new[]{"104","1283.36","0.1"},afterEdits.Result.Values.Select(c=>c.Value));
                            // RPT-39A: optional visual authoring is independent of every existing section.
                            var visualDraft=new IndependentVisualLayout(1,new IndependentVisualBlock[]{
                                new(Guid.NewGuid(),"text",Text:"عنوان آزمایش",TextStyle:"title",Alignment:"center"),
                                new(Guid.NewGuid(),"table",exprSchema.DatasetGuid),
                                new(Guid.NewGuid(),"spacer",HeightMm:12),
                                new(Guid.NewGuid(),"table",wideJoin.DatasetGuid),
                                new(Guid.NewGuid(),"pivot",exprSchema.DatasetGuid),
                                new(Guid.NewGuid(),"rowExpressions",exprSchema.DatasetGuid),
                                new(Guid.NewGuid(),"datasetExpressions",exprSchema.DatasetGuid),
                                new(Guid.NewGuid(),"pivotChart",exprSchema.DatasetGuid,MeasureGuid:exprPivot.Measures[0].MeasureGuid,ChartMode:"stacked"),
                                new(Guid.NewGuid(),"signature",Text:"امضا",TextStyle:"body",Alignment:"end")});
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,editedPivot.RevisionGuid,visualDraft,null));
                            config["Report:EnableIndependentVisualLayout"]="true";
                            try
                            {
                                var visualSaved=await layoutStore.SaveVisualLayout(wideSaved.Guid,editedPivot.RevisionGuid,visualDraft,null);
                                var visualJson=JsonSerializer.Serialize(visualDraft);
                                Assert.Equal(visualJson,JsonSerializer.Serialize(visualSaved.Document.VisualLayout));
                                Assert.Equal(visualJson,JsonSerializer.Serialize((await layoutStore.Open(wideSaved.Guid,null))!.Document.VisualLayout));
                                Assert.Equal(104,(await layoutRuntime.PreviewSavedPivot(wideSaved.Guid,visualSaved.RevisionGuid,exprSchema.DatasetGuid,null)).Result.SourceRows);
                                var visualPreview=await layoutRuntime.Preview(wideSaved.Guid,null);
                                Assert.Equal(visualSaved.RevisionGuid,visualPreview.RevisionGuid);
                                Assert.Equal(visualJson,JsonSerializer.Serialize(visualPreview.VisualLayout));
                                Assert.Equal(104,Assert.Single(visualPreview.VisualPivots!).Result.SourceRows);
                                Assert.Equal(new[]{"104","1283.36","0.1"},visualPreview.Expressions!.Single(e=>e.Scope=="dataset").Values.Select(v=>v.Value));
                                var visualPdf=IndependentPrintPdfPreview.Build(visualPreview,null);
                                Assert.Equal(new[]{"text","data","spacer","data","data","data","data","chart","signature"},
                                    visualPdf.Flow!.Select(b=>b.Kind));
                                Assert.Equal("stacked",visualPdf.Flow![7].Chart!.Mode);
                                using(var writer=new StringWriter())
                                {
                                    IndependentReportPrintHtml.Write(visualPdf,writer);
                                    var html=writer.ToString();
                                    Assert.Contains("<svg",html);
                                    Assert.Contains("1283.36",html);
                                    // The chart follows the data/formula blocks and precedes the signature.
                                    Assert.True(html.IndexOf("<svg",StringComparison.Ordinal)<html.IndexOf("امضا",StringComparison.Ordinal));
                                }
                                config["Report:EnableIndependentPivotPreview"]="false";
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));}
                                finally{config["Report:EnableIndependentPivotPreview"]="true";}
                                config["Report:EnableIndependentLayoutExpressions"]="false";
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));}
                                finally{config["Report:EnableIndependentLayoutExpressions"]="true";}

                                Assert.Equal(new[]{"104","1283.36","0.1"},(await layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,
                                    visualSaved.RevisionGuid,exprSchema.DatasetGuid,"dataset",null)).Result.Values.Select(v=>v.Value));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,visualSaved.RevisionGuid,
                                    visualDraft with{Blocks=new[]{new IndependentVisualBlock(Guid.NewGuid(),"pivot",wideJoin.DatasetGuid)}},null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,visualSaved.RevisionGuid,
                                    visualDraft with{Blocks=new[]{new IndependentVisualBlock(Guid.NewGuid(),"pivotChart",exprSchema.DatasetGuid,MeasureGuid:Guid.NewGuid(),ChartMode:"grouped")}},null));

                                Assert.Equal(2,visualSaved.Document.Expressions!.Count);
                                Assert.Single(visualSaved.Document.Pivots!);
                                Assert.Equal(exprPrint,visualSaved.Document.PrintSettings);
                                Assert.Equal(exprTable.TableGuid,Assert.Single(visualSaved.Document.Tables).Table.TableGuid);
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,editedPivot.RevisionGuid,null,null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,visualSaved.RevisionGuid,
                                    visualDraft with{Blocks=new[]{new IndependentVisualBlock(Guid.NewGuid(),"table",Guid.NewGuid())}},null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.Save(wideSaved.Guid,visualSaved.RevisionGuid,
                                    new IndependentLayoutDocument(1,visualSaved.Document.Tables){VisualLayout=visualDraft with{Blocks=visualDraft.Blocks.Reverse().ToArray()}},null));
                                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                                try{await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,visualSaved.RevisionGuid,null,null));}
                                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}

                                config["Report:EnableIndependentVisualLayout"]="false";
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,visualSaved.RevisionGuid,null,null));
                                var visualTables=await layoutStore.Save(wideSaved.Guid,visualSaved.RevisionGuid,new(1,visualSaved.Document.Tables),null);
                                var visualPrint=await layoutStore.SavePrintSettings(wideSaved.Guid,visualTables.RevisionGuid,exprPrint,null);
                                var visualPivot=await layoutStore.SavePivots(wideSaved.Guid,visualPrint.RevisionGuid,new[]{exprPivot},null);
                                var visualExpressions=await layoutStore.SaveExpressions(wideSaved.Guid,visualPivot.RevisionGuid,new[]{exprProgram,rowProgram},null);
                                Assert.All(new[]{visualTables,visualPrint,visualPivot,visualExpressions},saved=>
                                    Assert.Equal(visualJson,JsonSerializer.Serialize(saved.Document.VisualLayout)));
                                var unaffected=await layoutRuntime.Preview(wideSaved.Guid,null);
                                Assert.Null(unaffected.VisualLayout);Assert.Null(unaffected.VisualPivots);
                                Assert.Equal(new[]{"104","1283.36","0.1"},unaffected.Expressions!.Single(e=>e.Scope=="dataset").Values.Select(v=>v.Value));
                                // Legacy deletion must succeed and retain orphaned draft blocks.
                                var orphanedPivot=await layoutStore.SavePivots(wideSaved.Guid,visualExpressions.RevisionGuid,Array.Empty<ReportAdvancedPivotDefinition>(),null);
                                var orphaned=await layoutStore.SaveExpressions(wideSaved.Guid,orphanedPivot.RevisionGuid,Array.Empty<LayoutExpressionProgram>(),null);
                                Assert.Equal(visualJson,JsonSerializer.Serialize((await layoutStore.Open(wideSaved.Guid,null))!.Document.VisualLayout));
                                config["Report:EnableIndependentVisualLayout"]="true";
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutStore.SaveVisualLayout(wideSaved.Guid,orphaned.RevisionGuid,visualDraft,null));
                                await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.Preview(wideSaved.Guid,null));
                                var recoveredPivot=await layoutStore.SavePivots(wideSaved.Guid,orphaned.RevisionGuid,new[]{exprPivot},null);
                                var recoveredSources=await layoutStore.SaveExpressions(wideSaved.Guid,recoveredPivot.RevisionGuid,new[]{exprProgram,rowProgram},null);
                                var recoveredVisual=await layoutStore.SaveVisualLayout(wideSaved.Guid,recoveredSources.RevisionGuid,visualDraft,null);
                                editedPivot=await layoutStore.SaveVisualLayout(wideSaved.Guid,recoveredVisual.RevisionGuid,null,null);
                                Assert.Null(editedPivot.Document.VisualLayout);
                                Assert.Equal(2,editedPivot.Document.Expressions!.Count);
                                Assert.Single(editedPivot.Document.Pivots!);
                                Assert.Equal(exprPrint,editedPivot.Document.PrintSettings);
                                Assert.Equal(exprTable.TableGuid,Assert.Single(editedPivot.Document.Tables).Table.TableGuid);
                            }
                            finally{config["Report:EnableIndependentVisualLayout"]="false";}
                            var cleared=await layoutStore.SaveExpressions(wideSaved.Guid,editedPivot.RevisionGuid,Array.Empty<LayoutExpressionProgram>(),null);
                            Assert.Null(cleared.Document.Expressions);
                            Assert.Equal(exprTable.TableGuid,Assert.Single(cleared.Document.Tables).Table.TableGuid);
                            Assert.Equal(exprPrint,cleared.Document.PrintSettings);
                            Assert.Single(cleared.Document.Pivots!);
                            await Assert.ThrowsAsync<ServiceExeption>(()=>layoutRuntime.PreviewSavedExpressions(wideSaved.Guid,cleared.RevisionGuid,exprSchema.DatasetGuid,"dataset",null));
                            var restoredPivot=await layoutStore.SavePivots(wideSaved.Guid,cleared.RevisionGuid,original.Document.Pivots??Array.Empty<ReportAdvancedPivotDefinition>(),null);
                            var restoredPrint=await layoutStore.SavePrintSettings(wideSaved.Guid,restoredPivot.RevisionGuid,original.Document.PrintSettings,null);
                            await layoutStore.Save(wideSaved.Guid,restoredPrint.RevisionGuid,new(1,original.Document.Tables),null);
                        }
                        finally
                        {
                            config["Report:EnableIndependentTableLayouts"]="false";
                            config["Report:EnableIndependentPrintSettings"]="false";
                            config["Report:EnableIndependentPivotPreview"]="false";
                            config["Report:EnableIndependentLayoutExpressions"]="true";
                        }

                        config["Report:EnableTableFooterDatasetTotals"]="false";
                        try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewExpressions(wideSaved.Guid,exprProgram,null));}
                        finally{config["Report:EnableTableFooterDatasetTotals"]="true";}
                        config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                        try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewExpressions(wideSaved.Guid,exprProgram,null));}
                        finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    }
                    finally{config["Report:EnableIndependentLayoutExpressions"]="false";}

                    // RPT-37a: the pivot uses all 104 authorized rows, not the 100-row sample.
                    var pivotSchema=wideSaved.Schemas.Single(s=>s.DatasetGuid==wideQuery.DatasetGuid);
                    var pivotDefinition=new ReportPivotDefinition(1,pivotSchema.DatasetGuid,
                        TableLayoutField.From(pivotSchema.Columns[0]),TableLayoutField.From(pivotSchema.Columns[^1]),"countRows");
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewPivot(wideSaved.Guid,pivotDefinition,null));
                    config["Report:EnableIndependentPivotPreview"]="true";
                    try
                    {
                        var pivot=await independentPreview.PreviewPivot(wideSaved.Guid,pivotDefinition,null);
                        Assert.Equal(104,pivot.SourceRows);Assert.Equal("104",pivot.GrandTotal);
                        Assert.Equal("12.34",Assert.Single(pivot.Columns));
                        var pivotRow=Assert.Single(pivot.Rows);
                        Assert.Equal("104",Assert.Single(pivotRow.Cells));
                        var advanced=new ReportAdvancedPivotDefinition(2,pivotSchema.DatasetGuid,
                            new[]{pivotDefinition.Row},new[]{pivotDefinition.Column},new[]{
                                new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows"),
                                new ReportPivotMeasure(Guid.NewGuid(),"جمع","sum",pivotDefinition.Column),
                                new ReportPivotMeasure(Guid.NewGuid(),"میانگین","avg",pivotDefinition.Column)});
                        var multi=await independentPreview.PreviewAdvancedPivot(wideSaved.Guid,advanced,null);
                        Assert.Equal(104,multi.SourceRows);
                        Assert.Equal(new[]{"104","1283.36","12.34"},multi.GrandTotals);
                        Assert.Equal(new[]{"104","1283.36","12.34"},Assert.Single(Assert.Single(multi.Rows).Cells));
                        var calculated=new ReportPivotMeasure(Guid.NewGuid(),"بازسازی مجموع","formula",
                            Formula:new("multiply",Left:new("measure",MeasureGuid:advanced.Measures[0].MeasureGuid),
                                Right:new("measure",MeasureGuid:advanced.Measures[2].MeasureGuid)));
                        var calculatedResult=await independentPreview.PreviewAdvancedPivot(wideSaved.Guid,
                            advanced with{Measures=advanced.Measures.Append(calculated).ToArray()},null);
                        Assert.Equal(104,calculatedResult.SourceRows);
                        Assert.Equal(new[]{"104","1283.36","12.34","1283.36"},calculatedResult.GrandTotals);
                        // One-dimensional axes have no intermediate prefix, even when enabled.
                        var subtotalFlags=await independentPreview.PreviewAdvancedPivot(wideSaved.Guid,
                            advanced with{RowSubtotals=true,ColumnSubtotals=true,
                                Measures=advanced.Measures.Append(calculated).ToArray()},null);
                        Assert.Equal(104,subtotalFlags.SourceRows);
                        Assert.Single(subtotalFlags.Rows);Assert.Single(subtotalFlags.Columns);
                        Assert.Equal(calculatedResult.GrandTotals.ToArray(),subtotalFlags.GrandTotals.ToArray());
                        Assert.Equal(calculatedResult.GrandTotals.ToArray(),Assert.Single(Assert.Single(subtotalFlags.Rows).Cells).ToArray());
                        var filtered=await independentPreview.PreviewPivot(wideSaved.Guid,pivotDefinition,
                            new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))});
                        Assert.Equal(0,filtered.SourceRows);Assert.Equal("0",filtered.GrandTotal);Assert.Empty(filtered.Rows);
                        config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                        try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.PreviewPivot(wideSaved.Guid,pivotDefinition,null));}
                        finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    }
                    finally{config["Report:EnableIndependentPivotPreview"]="false";}

                    // RPT-36B.5: derive membership from complete authorized data, never from preview rows.
                    var groupedFooters=wideFooters.Select(req=>{
                        var grouping=new TableGrouping(1,Guid.NewGuid(),new[]{req.Table.Columns[^1].ColumnGuid});
                        return req with{Grouping=grouping,Footer=req.Footer with{Scope="group",GroupGuid=grouping.GroupingGuid}};
                    }).ToArray();
                    var groupTotals=await independentPreview.EvaluateGroupFooters(wideSaved.Guid,null,groupedFooters);
                    Assert.Equal(wideSaved.Guid,groupTotals.Guid);
                    Assert.Equal(groupedFooters.Select(req=>req.Grouping!.GroupingGuid),groupTotals.Tables.Select(t=>t.GroupingGuid));
                    Assert.Equal(new[]{wideJoin.DatasetGuid,wideQuery.DatasetGuid},groupTotals.Tables.Select(t=>t.DatasetGuid));
                    var nullGroup=Assert.Single(groupTotals.Tables[0].Groups);
                    Assert.Null(Assert.Single(nullGroup.Key));Assert.Equal(104,nullGroup.RowCount);
                    Assert.Equal(new string?[]{"1283.36",null,"104"},nullGroup.Cells.Select(cell=>cell.Value));
                    var queryGroup=Assert.Single(groupTotals.Tables[1].Groups);
                    Assert.Equal("12.34",Assert.Single(queryGroup.Key));Assert.Equal(104,queryGroup.RowCount);
                    Assert.Equal(new[]{"104","1283.36","104"},queryGroup.Cells.Select(cell=>cell.Value));
                    var groupBoth=await independentPreview.EvaluateGroupFooters(wideSaved.Guid,
                        new[]{new ReportParameterInput(rightDecimal.Id,new("value",new[]{"0.1"}))},groupedFooters);
                    var bothGroup=Assert.Single(groupBoth.Tables[0].Groups);
                    Assert.Equal("12.34",Assert.Single(bothGroup.Key));
                    Assert.Equal(new[]{"1283.36","1283.36","104"},bothGroup.Cells.Select(cell=>cell.Value));
                    var noGroups=await independentPreview.EvaluateGroupFooters(wideSaved.Guid,
                        new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))},groupedFooters);
                    Assert.All(noGroups.Tables,t=>Assert.Empty(t.Groups));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,groupedFooters));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateGroupFooters(wideSaved.Guid,null,wideFooters));
                    var badGrouping=groupedFooters[0] with{Grouping=groupedFooters[0].Grouping! with{KeyColumnGuids=new[]{Guid.NewGuid()}}};
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateGroupFooters(wideSaved.Guid,null,new[]{groupedFooters[1],badGrouping}));
                    config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateGroupFooters(wideSaved.Guid,null,groupedFooters));}
                    finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    config["Report:EnableTableFooterDatasetTotals"]="false";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateGroupFooters(wideSaved.Guid,null,groupedFooters));}
                    finally{config["Report:EnableTableFooterDatasetTotals"]="true";}

                    var changedRightTotals=await independentPreview.EvaluateDatasetFooters(wideSaved.Guid,
                        new[]{new ReportParameterInput(rightDecimal.Id,new("value",new[]{"0.1"}))},wideFooters);
                    Assert.Equal(new[]{"1283.36","1283.36","104"},changedRightTotals.Tables[0].Cells.Select(cell=>cell.Value));
                    Assert.Equal(new[]{"104","1283.36","104"},changedRightTotals.Tables[1].Cells.Select(cell=>cell.Value));
                    var emptyTotals=await independentPreview.EvaluateDatasetFooters(wideSaved.Guid,
                        new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))},wideFooters);
                    Assert.All(emptyTotals.Tables,t=>Assert.Equal(new string?[]{null,null,"0"},t.Cells.Select(cell=>cell.Value)));
                    var repeatFooters=mixedSaved.Schemas.Select(FooterRequestFor).ToArray();
                    var repeatTotals=await independentPreview.EvaluateDatasetFooters(mixedSaved.Guid,null,repeatFooters);
                    Assert.Equal(new[]{"1","0","1"},repeatTotals.Tables.Select(t=>t.Cells[^1].Value));
                    Assert.Equal(new string?[]{"1",null,"1"},repeatTotals.Tables.Select(t=>t.Cells[0].Value));
                    var proposed=wideFooters[0];
                    foreach(var bad in new[]{
                        proposed with{Table=proposed.Table with{DatasetGuid=Guid.NewGuid()}},
                        proposed with{Footer=proposed.Footer with{Scope="visibleRows"}},
                        proposed with{Footer=proposed.Footer with{Scope="group",GroupGuid=Guid.NewGuid()}},
                        proposed with{Footer=proposed.Footer with{TableGuid=Guid.NewGuid()}},
                        proposed with{Table=proposed.Table with{Columns=Array.Empty<TableLayoutColumn>()}}
                    })await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,new[]{wideFooters[1],bad}));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,new[]{proposed,proposed}));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(Guid.NewGuid(),null,wideFooters));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,
                        new[]{new ReportParameterInput(Guid.NewGuid(),new("value",new[]{"1"}))},wideFooters));
                    grants[1].IsDelete=true;await db.SaveChangesAsync();
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters));}
                    finally{grants[1].IsDelete=false;await db.SaveChangesAsync();}
                    config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters));}
                    finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                    accessor.HttpContext!.Request.Headers["UserRole"]="102";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters));}
                    finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                    using(var footerCanceled=new CancellationTokenSource())
                    {
                        footerCanceled.Cancel();
                        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentPreview.EvaluateDatasetFooters(wideSaved.Guid,null,wideFooters,footerCanceled.Token));
                    }
                    var unchangedWide=await independentPreview.Preview(wideSaved.Guid,null);
                    Assert.All(unchangedWide.Datasets,d=>{Assert.Equal(100,d.Rows.Count);Assert.True(d.HasMore);});
                }
                finally{config["Report:EnableTableFooterDatasetTotals"]="false";}

                // All sources must pass preflight before any result is returned.
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,chosenOne));}
                finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                await source.ExecuteAsync("REVOKE SELECT ON OBJECT::dbo.LabFkChild FROM "+principal);
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,chosenOne));}
                finally{await source.ExecuteAsync("GRANT SELECT ON OBJECT::dbo.LabFkChild TO "+principal);}
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,chosenOne));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                using(var previewCanceled=new CancellationTokenSource())
                {
                    previewCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentPreview.Preview(savedIndependent.Guid,chosenOne,previewCanceled.Token));
                }
                Assert.Equal("1",Assert.Single(Assert.Single((await independentPreview.Preview(savedIndependent.Guid,chosenOne)).Datasets[0].Rows)));
                // RPT-35E.1: the existing RPT-34 lookup graph must authorize shared inputs across occurrences.
                var independentCascadeA=new IndependentDatasetReference(Guid.NewGuid(),"وابستگی اول","query",cascadeDesign.Guid);
                var independentCascadeB=independentCascadeA with{DatasetGuid=Guid.NewGuid(),Label="وابستگی دوم"};
                var independentCascade=await independentResolver.Capture(new(1,new[]{independentCascadeA,independentCascadeB}));
                var independentCascadeDocument=new ReportParameterDocument(1,boundDocument.Parameters.Select(p=>p with{
                    Bindings=independentCascade.TargetCatalog.Targets.Where(t=>string.Equals(t.Binding.SqlParameter,
                        p.Bindings.Single().SqlParameter,StringComparison.OrdinalIgnoreCase)).Select(t=>t.Binding).ToArray()}).ToArray());
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Create("وابستگی غیرفعال",
                    independentCascade.Identity,independentCascadeDocument,CascadeInputs("5","105")));
                config["Report:EnableIndependentDatasetLookups"]="true";
                var independentLookupAccess=await IndependentAccess();
                Assert.True(independentLookupAccess.CanUseIndependentReports&&independentLookupAccess.CanUseIndependentLookups);
                config["Report:EnableReportParameterProfiles"]="false";
                try
                {
                    var noProfiles=await IndependentAccess();
                    Assert.True(noProfiles.CanUseIndependentReports);
                    Assert.False(noProfiles.CanUseIndependentLookups);
                }
                finally{config["Report:EnableReportParameterProfiles"]="true";}
                config["Report:EnableIndependentDatasetLookups"]="false";
                try
                {
                    var noIndependentLookup=await IndependentAccess();
                    Assert.True(noIndependentLookup.CanUseIndependentReports&&noIndependentLookup.CanManageParameters);
                    Assert.False(noIndependentLookup.CanUseIndependentLookups);
                }
                finally{config["Report:EnableIndependentDatasetLookups"]="true";}
                Assert.True((await IndependentAccess()).CanUseIndependentLookups);
                var independentCascadeSaved=await independentStore.Create("وابستگی مشترک",independentCascade.Identity,
                    independentCascadeDocument,CascadeInputs("5","105"));
                Assert.All((await independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("5","105"))).Datasets,
                    d=>Assert.Equal("105",Assert.Single(Assert.Single(d.Rows))));
                Assert.All((await independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("6","100","2"))).Datasets,
                    d=>Assert.Equal("100",Assert.Single(Assert.Single(d.Rows))));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Create("عضویت نامعتبر",
                    independentCascade.Identity,independentCascadeDocument,CascadeInputs("5","900")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("5","105","2")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("5","100")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("5","900")));
                config["Report:EnableTableFooterDatasetTotals"]="true";
                try
                {
                    var cascadeFooters=independentCascadeSaved.Schemas.Select(FooterRequestFor).ToArray();
                    Assert.All((await independentPreview.EvaluateDatasetFooters(independentCascadeSaved.Guid,CascadeInputs("5","105"),cascadeFooters)).Tables,
                        t=>Assert.Equal(new[]{"105","105","1"},t.Cells.Select(cell=>cell.Value)));
                    Assert.All((await independentPreview.EvaluateDatasetFooters(independentCascadeSaved.Guid,CascadeInputs("6","100","2"),cascadeFooters)).Tables,
                        t=>Assert.Equal(new[]{"100","100","1"},t.Cells.Select(cell=>cell.Value)));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(
                        independentCascadeSaved.Guid,CascadeInputs("5","900"),cascadeFooters));
                    config["Report:EnableIndependentDatasetLookups"]="false";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.EvaluateDatasetFooters(
                        independentCascadeSaved.Guid,CascadeInputs("5","105"),cascadeFooters));}
                    finally{config["Report:EnableIndependentDatasetLookups"]="true";}
                }
                finally{config["Report:EnableTableFooterDatasetTotals"]="false";}
                foreach(var lookupFlag in new[]{"EnableParameterTableLookups","EnableParameterCascades","EnableParameterQueryLookups",
                    "EnableParameterQueryInputBindings","EnableReportParameterProfiles","EnableIndependentDatasetLookups"})
                {
                    config["Report:"+lookupFlag]="false";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(
                        independentCascadeSaved.Guid,CascadeInputs("5","105")));}
                    finally{config["Report:"+lookupFlag]="true";}
                }
                parentGrant.IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(
                    independentCascadeSaved.Guid,CascadeInputs("5","105")));}
                finally{parentGrant.IsDelete=false;await db.SaveChangesAsync();}
                // Table and approved view lookup descriptors are checked against the owning catalog.
                var independentLookupParam=independentParam with{ValueSource="table",Presentation=new("پروژه","select",0),TableSource=fkDestination};
                var independentLookupSaved=await independentStore.Create("مقادیر مشترک جدول",independentResolved.Identity,
                    new(1,new[]{independentLookupParam}),null);
                Assert.All((await independentPreview.Preview(independentLookupSaved.Guid,null)).Datasets,
                    d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentLookupSaved.Guid,new[]{
                    new ReportParameterInput(independentLookupParam.Id,new("value",new[]{"2"}))}));
                var independentViewRef=new IndependentDatasetReference(Guid.NewGuid(),"گزینه نمای تاییدشده","query",viewDesign.Guid);
                var independentView=await independentResolver.Capture(new(1,new[]{independentViewRef}));
                var independentViewParam=viewParameter with{Bindings=independentView.TargetCatalog.Targets.Select(t=>t.Binding).ToArray()};
                var independentViewSaved=await independentStore.Create("گزارش نمای تاییدشده",independentView.Identity,new(1,new[]{independentViewParam}),null);
                Assert.Equal("105",Assert.Single(Assert.Single(Assert.Single((await independentPreview.Preview(independentViewSaved.Guid,null)).Datasets).Rows)));
                config["Report:EnableParameterViewLookups"]="false";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentViewSaved.Guid,null));}
                finally{config["Report:EnableParameterViewLookups"]="true";}
                // RPT-35E.2: discover options from the stored definition without requiring unrelated runtime inputs.
                var independentOptions=new IndependentReportOptionsService(independentStore,independentResolver,policy,external,config,lookup,queryLookup);
                var independentRootPage=await independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1);
                Assert.Equal((await profiles.SavedOptions(boundProfile.Guid,regionParameter.Id,1)).Options.ToArray(),independentRootPage.Options.ToArray());
                Assert.Equal(new[]{"2","5"},(await independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1,boundEmptyContext)).Options.Select(o=>o.Value));
                Assert.Equal("6",Assert.Single((await independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1,BoundRegion("2"))).Options).Value);
                Assert.Equal("5",Assert.Single((await independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1,boundEmptyContext,"5")).Options).Value);
                var independentParents=new[]{new ReportParameterInput(boundArea.Id,new("value",new[]{"5"}))};
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single((await independentOptions.SavedOptions(
                    independentCascadeSaved.Guid,childParameter.Id,1,independentParents,"نهایی")).Options));
                Assert.Empty((await independentOptions.SavedOptions(independentCascadeSaved.Guid,childParameter.Id,1,boundEmptyContext)).Options);
                Assert.Equal("100",Assert.Single((await independentOptions.SavedOptions(independentCascadeSaved.Guid,
                    childParameter.Id,1,ParentInputs("6","2"))).Options).Value);
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1,BoundRegion("900")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,boundArea.Id,1,CascadeInputs("5","105")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1,independentParents));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,childParameter.Id,1,ParentInputs("5","2")));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,Guid.NewGuid(),1));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,0));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1,search:new string('a',129)));
                Assert.Equal("1",Assert.Single((await independentOptions.SavedOptions(independentLookupSaved.Guid,independentLookupParam.Id,1)).Options).Value);
                Assert.Equal("105",Assert.Single((await independentOptions.SavedOptions(independentViewSaved.Guid,independentViewParam.Id,1,search:"نهایی")).Options).Value);
                var independentRootQueryRef=new IndependentDatasetReference(Guid.NewGuid(),"گزینه کوئری مستقل","query",integerDesign.Guid);
                var independentRootQuery=await independentResolver.Capture(new(1,new[]{independentRootQueryRef}));
                var independentRootQueryParam=queryParameter with{Bindings=independentRootQuery.TargetCatalog.Targets.Select(t=>t.Binding).ToArray()};
                var independentRootQuerySaved=await independentStore.Create("گزینه‌های کوئری مستقل",independentRootQuery.Identity,
                    new(1,new[]{independentRootQueryParam}),null);
                var independentQueryOptions=await independentOptions.SavedOptions(independentRootQuerySaved.Guid,independentRootQueryParam.Id,1,search:"نهایی");
                Assert.Equal("105",Assert.Single(independentQueryOptions.Options).Value);
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(savedIndependent.Guid,independentParam.Id,1));
                foreach(var independentOptionFlag in new[]{"EnableParameterTableLookups","EnableParameterCascades","EnableParameterQueryLookups",
                    "EnableParameterQueryInputBindings","EnableReportParameterProfiles","EnableIndependentDatasetLookups"})
                {
                    config["Report:"+independentOptionFlag]="false";
                    try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(
                        independentCascadeSaved.Guid,childParameter.Id,1,independentParents));}
                    finally{config["Report:"+independentOptionFlag]="true";}
                }
                parentGrant.IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(
                    independentCascadeSaved.Guid,childParameter.Id,1,independentParents));}
                finally{parentGrant.IsDelete=false;await db.SaveChangesAsync();}
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1));}
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                var independentOptionRef=await db.IndependentReportDataset.AsNoTracking().SingleAsync(r=>r.ReportDesignGuid==independentCascadeSaved.Guid&&r.Position==0);
                await source.ExecuteAsync("UPDATE dbo.IndependentReportDataset SET Position=7 WHERE GUID=@id",new{id=independentOptionRef.GUID});
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1));}
                finally{await source.ExecuteAsync("UPDATE dbo.IndependentReportDataset SET Position=0 WHERE GUID=@id",new{id=independentOptionRef.GUID});}
                using(var independentOptionsCanceled=new CancellationTokenSource())
                {
                    independentOptionsCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>independentOptions.SavedOptions(
                        independentCascadeSaved.Guid,regionParameter.Id,1,ct:independentOptionsCanceled.Token));
                }
                Assert.Equal("105",Assert.Single((await independentOptions.SavedOptions(
                    independentCascadeSaved.Guid,childParameter.Id,1,independentParents)).Options).Value);
                // RPT-35F.1a: client receives an opaque draft handle, not a trusted routing map.
                var p35DraftClock=new IndependentDraftTestClock();
                var p35DraftRegistry=new IndependentReportDraftRegistry(p35DraftClock);
                var p35Authoring=new IndependentReportDraftService(p35DraftRegistry,independentResolver,independentPreflight,
                    independentStore,store,policy,external,config,lookup,queryLookup);
                // RPT-35F.1b: the saved authoring definition is readable without runtime samples.
                var p35Definition=await p35Authoring.SavedDefinition(independentCascadeSaved.Guid);
                Assert.Equal(independentCascadeSaved.Guid,p35Definition.Guid);
                Assert.Equal(independentCascadeSaved.Name,p35Definition.Name);
                Assert.False(p35Definition.MetadataVerified);
                Assert.False(p35Definition.ExecutionAllowed);
                Assert.Equal(catalog.GUID,p35Definition.CatalogGuid);
                Assert.Equal(independentCascade.Identity.Manifest.Datasets.ToArray(),p35Definition.Manifest.Datasets.ToArray());
                Assert.Equal(independentCascade.TargetCatalog.Targets.ToArray(),p35Definition.Targets.Select(t=>t.Target).ToArray());
                Assert.Equal(independentCascadeDocument.Parameters.SelectMany(p=>p.Bindings).ToArray(),
                    p35Definition.Parameters.Parameters.SelectMany(p=>p.Bindings).ToArray());
                using(var p35DefinitionJson=System.Text.Json.JsonDocument.Parse(System.Text.Json.JsonSerializer.Serialize(p35Definition)))
                {
                    var p35Root=p35DefinitionJson.RootElement;
                    foreach(var hidden in new[]{"Identity","Routes","Schemas","Rows","Samples","SampleInputs","OwnerRoleGuid","OrganizationGuid"})
                        Assert.False(p35Root.TryGetProperty(hidden,out _));
                }
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.SavedDefinition(Guid.NewGuid()));
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.SavedDefinition(independentCascadeSaved.Guid));}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.SavedDefinition(independentCascadeSaved.Guid));}
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                config["Report:EnableIndependentDatasetDesigns"]="false";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.SavedDefinition(independentCascadeSaved.Guid));}
                finally{config["Report:EnableIndependentDatasetDesigns"]="true";}
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.SavedDefinition(savedIndependent.Guid));}
                finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                using(var p35DefinitionCanceled=new CancellationTokenSource())
                {
                    p35DefinitionCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>p35Authoring.SavedDefinition(
                        independentCascadeSaved.Guid,p35DefinitionCanceled.Token));
                }
                var p35Captured=await p35Authoring.Capture(independentManifest);
                Assert.False(p35Captured.MetadataVerified);Assert.False(p35Captured.ExecutionAllowed);
                Assert.Equal(p35DraftClock.Now.AddMinutes(15),p35Captured.ExpiresAt);
                Assert.Equal(catalog.GUID,p35Captured.CatalogGuid);
                Assert.Equal(independentManifest.Datasets.Select(d=>d.DatasetGuid),p35Captured.Targets.Select(t=>t.DatasetGuid));
                Assert.Equal(3,p35Captured.Targets.Select(t=>t.Target.Binding.DatasetGuid).Distinct().Count());
                Assert.Equal(p35Captured.Targets.ToArray(),(await p35Authoring.Read(p35Captured.DraftGuid)).Targets.ToArray());
                var p35CapturedParameter=independentParam with{Bindings=p35Captured.Targets.Select(t=>t.Target.Binding).ToArray()};
                var p35CapturedDocument=new ReportParameterDocument(1,new[]{p35CapturedParameter});
                Assert.True((await p35Authoring.Validate(p35Captured.DraftGuid,p35CapturedDocument,null)).MetadataVerified);
                var p35Recaptured=await p35Authoring.Capture(independentManifest);
                Assert.NotEqual(p35Captured.DraftGuid,p35Recaptured.DraftGuid);
                Assert.NotEqual(p35Captured.Targets[1].Target.Binding.DatasetGuid,p35Recaptured.Targets[1].Target.Binding.DatasetGuid);
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Validate(p35Recaptured.DraftGuid,p35CapturedDocument,null));
                var p35CreatedFromDraft=await p35Authoring.Create(p35Captured.DraftGuid,"گزارش از پیش‌نویس",p35CapturedDocument,null);
                Assert.All((await independentPreview.Preview(p35CreatedFromDraft.Guid,null)).Datasets,
                    d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                var p35DraftStored=await independentStore.Open(p35CreatedFromDraft.Guid,null);
                Assert.Equal(p35CapturedParameter.Bindings.ToArray(),Assert.Single(p35DraftStored.Parameters.Parameters).Bindings.ToArray());
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(Guid.NewGuid()));
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Capture(new(1,new[]{independentQuery with{DesignGuid=Guid.NewGuid()}})));
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try
                {
                    await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(p35Captured.DraftGuid));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Create(p35Captured.DraftGuid,"غیرمجاز",p35CapturedDocument,null));
                    await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Discard(p35Captured.DraftGuid));
                }
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                accessor.HttpContext!.Request.Headers["UserRole"]="102";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(p35Captured.DraftGuid));}
                finally{accessor.HttpContext.Request.Headers["UserRole"]="101";config["Report:CustomQueryAuthorRoles:1"]=null;}
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(p35Captured.DraftGuid));}
                finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                var p35CascadeDraft=await p35Authoring.Capture(independentCascade.Identity.Manifest);
                var p35CascadeDraftDoc=new ReportParameterDocument(1,boundDocument.Parameters.Select(p=>p with{
                    Bindings=p35CascadeDraft.Targets.Select(t=>t.Target).Where(t=>string.Equals(t.Binding.SqlParameter,
                        p.Bindings.Single().SqlParameter,StringComparison.OrdinalIgnoreCase)).Select(t=>t.Binding).ToArray()}).ToArray());
                Assert.Equal("105",Assert.Single((await p35Authoring.Options(p35CascadeDraft.DraftGuid,p35CascadeDraftDoc,
                    childParameter.Id,1,independentParents,"نهایی")).Options).Value);
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Options(p35CascadeDraft.DraftGuid,p35CascadeDraftDoc,
                    childParameter.Id,1,ParentInputs("5","2")));
                config["Report:EnableIndependentDatasetLookups"]="false";
                try{await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Options(p35CascadeDraft.DraftGuid,p35CascadeDraftDoc,
                    childParameter.Id,1,independentParents));}
                finally{config["Report:EnableIndependentDatasetLookups"]="true";}
                Assert.True(await p35Authoring.Discard(p35Recaptured.DraftGuid));
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(p35Recaptured.DraftGuid));
                using(var p35DraftCanceled=new CancellationTokenSource())
                {
                    p35DraftCanceled.Cancel();
                    await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>p35Authoring.Read(p35Captured.DraftGuid,p35DraftCanceled.Token));
                }
                // Two active drafts remain. Scope capacity is fixed and expired entries are reclaimed.
                var p35ExtraDrafts=new List<Guid>();
                for(var i=2;i<IndependentReportDraftRegistry.ScopeCapacity;i++)
                    p35ExtraDrafts.Add((await p35Authoring.Capture(new(1,new[]{independentQuery}))).DraftGuid);
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Capture(new(1,new[]{independentQuery})));
                p35DraftClock.Now=p35Captured.ExpiresAt;
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Read(p35Captured.DraftGuid));
                await Assert.ThrowsAsync<ServiceExeption>(()=>p35Authoring.Validate(p35CascadeDraft.DraftGuid,p35CascadeDraftDoc,null));
                var p35AfterExpiry=await p35Authoring.Capture(new(1,new[]{independentQuery}));
                Assert.True(p35AfterExpiry.ExpiresAt>p35DraftClock.Now);
                Assert.True(await p35Authoring.Discard(p35AfterExpiry.DraftGuid));
                // Durable report survives expiry of the in-memory authoring draft.
                Assert.Equal(p35CreatedFromDraft.Guid,(await independentStore.Open(p35CreatedFromDraft.Guid,null)).Guid);
                // RPT-35F.5: actual HTTP calls resolve independent services with a fresh request scope.
                const string independentRoot="/Report/Report/Designer/IndependentReports/";
                async Task<T> IndependentPost<T>(string route,object body)
                {
                    using var response=await http.PostAsJsonAsync(independentRoot+route,body);
                    Assert.True(response.Headers.CacheControl?.NoStore==true);
                    response.EnsureSuccessStatusCode();
                    return (await response.Content.ReadFromJsonAsync<T>())!;
                }
                async Task IndependentDenied(string route,object body)
                {
                    using var response=await http.PostAsJsonAsync(independentRoot+route,body);
                    Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
                    Assert.True(response.Headers.CacheControl?.NoStore==true);
                    using var error=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
                    Assert.Equal("message",Assert.Single(error.RootElement.EnumerateObject()).Name);
                    Assert.Equal("درخواست گزارش مستقل معتبر نیست یا در دسترس نیست.",error.RootElement.GetProperty("message").GetString());
                }
                var httpDraft=await IndependentPost<IndependentReportDraftDto>("Draft/Capture",new IndependentDraftCaptureCommand(independentManifest));
                Assert.Equal(catalog.GUID,httpDraft.CatalogGuid);
                Assert.False(httpDraft.MetadataVerified);Assert.False(httpDraft.ExecutionAllowed);
                Assert.Equal(independentManifest.Datasets.ToArray(),httpDraft.Manifest.Datasets.ToArray());
                Assert.Equal(3,httpDraft.Targets.Select(t=>t.Target.Binding.DatasetGuid).Distinct().Count());
                Assert.Equal(httpDraft.Targets.ToArray(),(await IndependentPost<IndependentReportDraftDto>("Draft/Read",
                    new IndependentDraftReadQuery(httpDraft.DraftGuid))).Targets.ToArray());
                var httpParameter=independentParam with{Bindings=httpDraft.Targets.Select(t=>t.Target.Binding).ToArray()};
                var httpDocument=new ReportParameterDocument(1,new[]{httpParameter});
                var httpValidation=await IndependentPost<IndependentReportDraftValidation>("Draft/Validate",
                    new IndependentDraftValidateCommand(httpDraft.DraftGuid,httpDocument));
                Assert.True(httpValidation.MetadataVerified);Assert.False(httpValidation.ExecutionAllowed);
                Assert.Equal(independentManifest.Datasets.Select(d=>d.DatasetGuid),httpValidation.Schemas.Select(s=>s.DatasetGuid));
                var httpReportCount=await db.IndependentReportDesign.CountAsync();
                // Different capture of composition allocates distinct target identities; never accept old bindings.
                await IndependentDenied("Create",new IndependentReportCreateCommand(httpDraft.DraftGuid,"نامعتبر",p35CapturedDocument));
                Assert.Equal(httpReportCount,await db.IndependentReportDesign.CountAsync());
                var httpSaved=await IndependentPost<IndependentReportDraftSaved>("Create",
                    new IndependentReportCreateCommand(httpDraft.DraftGuid,"گزارش HTTP مستقل",httpDocument));
                Assert.Equal(httpReportCount+1,await db.IndependentReportDesign.CountAsync());
                Assert.True(httpSaved.MetadataVerified);Assert.False(httpSaved.ExecutionAllowed);
                var httpList=await IndependentPost<IndependentReportDesignPage>("List",new IndependentReportListQuery());
                Assert.Contains(httpList.Items,d=>d.Guid==httpSaved.Guid&&d.Name==httpSaved.Name);
                var httpDefinition=await IndependentPost<IndependentReportSavedDefinition>("Definition",new IndependentReportDefinitionQuery(httpSaved.Guid));
                Assert.False(httpDefinition.MetadataVerified);Assert.False(httpDefinition.ExecutionAllowed);
                Assert.Equal(httpDraft.Targets.ToArray(),httpDefinition.Targets.ToArray());
                Assert.Equal(httpParameter.Bindings.ToArray(),Assert.Single(httpDefinition.Parameters.Parameters).Bindings.ToArray());
                var httpPreview=await IndependentPost<IndependentReportPreview>("Preview",new IndependentReportPreviewQuery(httpSaved.Guid));
                Assert.Equal(independentManifest.Datasets.Select(d=>d.DatasetGuid),httpPreview.Datasets.Select(d=>d.DatasetGuid));
                Assert.All(httpPreview.Datasets,d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));

                // RPT-36D.2: real HTTP layout authoring with fresh request scopes.
                var httpLayoutOpen=new IndependentLayoutOpenQuery(httpSaved.Guid);
                var httpLayoutPreview=new IndependentLayoutPreviewQuery(httpSaved.Guid);
                var httpLayoutDocument=new IndependentLayoutDocument(1,httpSaved.Schemas.Select(FooterRequestFor)
                    .Select(req=>new IndependentTableDesign(req.Table,req.Footer)).ToArray());
                var httpLayoutCreate=new IndependentLayoutSaveCommand(httpSaved.Guid,null,httpLayoutDocument);
                Assert.False((await IndependentAccess()).CanUseIndependentTableLayouts);
                await IndependentDenied("Layout/Open",httpLayoutOpen);
                await IndependentDenied("Layout/Save",httpLayoutCreate);
                await IndependentDenied("Layout/Preview",httpLayoutPreview);
                config["Report:EnableIndependentTableLayouts"]="true";
                try
                {
                    Assert.True((await IndependentAccess()).CanUseIndependentTableLayouts);
                    var noLayout=await IndependentPost<IndependentLayoutState>("Layout/Open",httpLayoutOpen);
                    Assert.Equal(httpSaved.Guid,noLayout.ReportGuid);Assert.Null(noLayout.RevisionGuid);Assert.Null(noLayout.Document);
                    var httpUnconfigured=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",httpLayoutPreview);
                    Assert.Null(httpUnconfigured.RevisionGuid);Assert.Empty(httpUnconfigured.Tables);
                    await IndependentDenied("Layout/Preview",new{reportGuid=httpSaved.Guid,rows=new[]{new[]{"untrusted"}}});
                    await IndependentDenied("Layout/Save",new{reportGuid=httpSaved.Guid,document=httpLayoutDocument});
                    await IndependentDenied("Layout/Save",new{reportGuid=httpSaved.Guid,expectedRevisionGuid=(Guid?)null,
                        document=httpLayoutDocument,rows=new[]{new[]{"untrusted"}}});
                    await IndependentDenied("Layout/Save",httpLayoutCreate with{ExpectedRevisionGuid=Guid.Empty});
                    await IndependentDenied("Layout/Save",httpLayoutCreate with{Document=httpLayoutDocument with{
                        Tables=new[]{httpLayoutDocument.Tables[0],httpLayoutDocument.Tables[0]}}});
                    await IndependentDenied("Layout/Open",httpLayoutOpen with{ReportGuid=Guid.NewGuid()});
                    var createdLayout=await IndependentPost<IndependentLayoutState>("Layout/Save",httpLayoutCreate);
                    Assert.Equal(httpSaved.Guid,createdLayout.ReportGuid);Assert.NotNull(createdLayout.RevisionGuid);
                    Assert.NotEqual(Guid.Empty,createdLayout.RevisionGuid!.Value);
                    Assert.Equal(httpLayoutDocument.Tables.Select(t=>t.Table.TableGuid),createdLayout.Document!.Tables.Select(t=>t.Table.TableGuid));
                    await IndependentDenied("Layout/Preview",httpLayoutPreview);
                    config["Report:EnableTableFooterDatasetTotals"]="true";
                    try
                    {
                        var httpRendered=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",httpLayoutPreview);
                        Assert.Equal(createdLayout.RevisionGuid,httpRendered.RevisionGuid);
                        Assert.Equal(httpSaved.Guid,httpRendered.ReportGuid);
                        Assert.Equal(httpLayoutDocument.Tables.Select(t=>t.Table.TableGuid),httpRendered.Tables.Select(t=>t.Header.Layout.TableGuid));
                        Assert.All(httpRendered.Tables,t=>Assert.Equal(new[]{"1","1","1"},t.Cells.Select(cell=>cell.Value)));
                        Assert.All(httpRendered.Preview.Datasets,d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                    }
                    finally{config["Report:EnableTableFooterDatasetTotals"]="false";}
                    var readLayout=await IndependentPost<IndependentLayoutState>("Layout/Open",httpLayoutOpen);
                    Assert.Equal(createdLayout.RevisionGuid,readLayout.RevisionGuid);
                    Assert.Equal(JsonSerializer.Serialize(createdLayout.Document),JsonSerializer.Serialize(readLayout.Document));
                    await IndependentDenied("Layout/Save",httpLayoutCreate);
                    var replacedLayout=await IndependentPost<IndependentLayoutState>("Layout/Save",httpLayoutCreate with{
                        ExpectedRevisionGuid=createdLayout.RevisionGuid,Document=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>())});
                    Assert.NotEqual(createdLayout.RevisionGuid,replacedLayout.RevisionGuid);Assert.Empty(replacedLayout.Document!.Tables);
                    var httpCleared=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",httpLayoutPreview);
                    Assert.Equal(replacedLayout.RevisionGuid,httpCleared.RevisionGuid);Assert.Empty(httpCleared.Tables);
                    await IndependentDenied("Layout/Save",httpLayoutCreate with{ExpectedRevisionGuid=createdLayout.RevisionGuid});
                    Assert.Equal(replacedLayout.RevisionGuid,(await IndependentPost<IndependentLayoutState>("Layout/Open",httpLayoutOpen)).RevisionGuid);
                    Assert.Equal(1,await db.IndependentReportLayout.CountAsync(r=>r.ReportDesignGuid==httpSaved.Guid));
                    config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                    try
                    {
                        await IndependentDenied("Layout/Open",httpLayoutOpen);
                        await IndependentDenied("Layout/Preview",httpLayoutPreview);
                        await IndependentDenied("Layout/Save",httpLayoutCreate with{ExpectedRevisionGuid=replacedLayout.RevisionGuid});
                    }
                    finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                    config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                    http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                    try
                    {
                        await IndependentDenied("Layout/Open",httpLayoutOpen);
                        await IndependentDenied("Layout/Preview",httpLayoutPreview);
                        await IndependentDenied("Layout/Save",httpLayoutCreate with{ExpectedRevisionGuid=replacedLayout.RevisionGuid});
                    }
                    finally{http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");config["Report:CustomQueryAuthorRoles:1"]=null;}
                    fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                    try{await IndependentDenied("Layout/Open",httpLayoutOpen);}
                    finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                    config["Report:EnableIndependentDatasetDesigns"]="false";
                    try
                    {
                        Assert.False((await IndependentAccess()).CanUseIndependentTableLayouts);
                        await IndependentDenied("Layout/Open",httpLayoutOpen);
                    }
                    finally{config["Report:EnableIndependentDatasetDesigns"]="true";}
                    Assert.All((await IndependentPost<IndependentReportPreview>("Preview",new IndependentReportPreviewQuery(httpSaved.Guid))).Datasets,
                        d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                }
                finally{config["Report:EnableIndependentTableLayouts"]="false";}
                await IndependentDenied("Layout/Open",httpLayoutOpen);
                Assert.False((await IndependentAccess()).CanUseIndependentTableLayouts);

                var httpNoMatch=await IndependentPost<IndependentReportPreview>("Preview",
                    new IndependentReportPreviewQuery(httpSaved.Guid,new[]{new ReportParameterInput(httpParameter.Id,new("value",new[]{"938271234"}))}));
                Assert.All(httpNoMatch.Datasets,d=>Assert.Empty(d.Rows));

                var httpCascade=await IndependentPost<IndependentReportDraftDto>("Draft/Capture",new IndependentDraftCaptureCommand(independentCascade.Identity.Manifest));
                // RPT-35F.10B: independent draft metadata never needs a legacy design ID.
                var independentColumnsRequest=new IndependentDraftQuerySourceColumnsQuery(httpCascade.DraftGuid,optionQuery.QueryGuid,optionQuery.RevisionGuid);
                var independentInputsRequest=new IndependentDraftQuerySourceInputsQuery(httpCascade.DraftGuid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid);
                var independentBoundRequest=new IndependentDraftBoundQuerySourceColumnsQuery(httpCascade.DraftGuid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid,
                    new[]{new QueryLookupInput("@parent","integer","1")});
                var independentColumns=await IndependentPost<CustomQueryVerifiedMetadata>("Draft/QuerySourceColumns",independentColumnsRequest);
                Assert.Equal(verifiedColumns.Columns.ToArray(),independentColumns.Columns.ToArray());
                Assert.Equal(optionQuery.QueryGuid,independentColumns.QueryGuid);
                Assert.Equal(optionQuery.RevisionGuid,independentColumns.RevisionGuid);
                Assert.True(independentColumns.MetadataVerified);Assert.False(independentColumns.ExecutionAllowed);
                var independentInputCatalog=await IndependentPost<QueryLookupInputCatalog>("Draft/QuerySourceInputs",independentInputsRequest);
                Assert.Equal(declarations.Inputs.ToArray(),independentInputCatalog.Inputs.ToArray());
                Assert.False(independentInputCatalog.MetadataVerified);Assert.False(independentInputCatalog.ExecutionAllowed);
                var independentBoundColumns=await IndependentPost<CustomQueryVerifiedMetadata>("Draft/BoundQuerySourceColumns",independentBoundRequest);
                Assert.True(independentBoundColumns.MetadataVerified);Assert.False(independentBoundColumns.ExecutionAllowed);
                Assert.NotEmpty(independentBoundColumns.Columns);
                await IndependentDenied("Draft/QuerySourceColumns",independentColumnsRequest with{RevisionGuid=Guid.NewGuid()});
                await IndependentDenied("Draft/QuerySourceColumns",new IndependentDraftQuerySourceColumnsQuery(httpCascade.DraftGuid,areaLookupQuery.QueryGuid,areaLookupQuery.RevisionGuid));
                await IndependentDenied("Draft/QuerySourceInputs",independentInputsRequest with{DraftGuid=Guid.NewGuid()});
                await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest with{SampleInputs=new[]{new QueryLookupInput("@parent","text","1")}});
                await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest with{SampleInputs=Array.Empty<QueryLookupInput>()});
                await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest with{SampleInputs=Enumerable.Repeat(new QueryLookupInput("@parent","integer","1"),9).ToArray()});
                await IndependentDenied("Draft/QuerySourceColumns",new{independentColumnsRequest.DraftGuid,independentColumnsRequest.QueryGuid,independentColumnsRequest.RevisionGuid,CatalogGuid=catalog.GUID});
                foreach(var metadataFlag in new[]{"EnableIndependentDatasetLookups","EnableReportParameterProfiles","EnableParameterQueryLookups","EnableParameterQueryInputBindings"})
                {
                    config["Report:"+metadataFlag]="false";
                    try
                    {
                        await IndependentDenied("Draft/QuerySourceInputs",independentInputsRequest);
                        await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest);
                        if(metadataFlag!="EnableParameterQueryInputBindings")
                            await IndependentDenied("Draft/QuerySourceColumns",independentColumnsRequest);
                        else
                            Assert.True((await IndependentPost<CustomQueryVerifiedMetadata>("Draft/QuerySourceColumns",independentColumnsRequest)).MetadataVerified);
                    }
                    finally{config["Report:"+metadataFlag]="true";}
                }
                var httpCascadeDoc=new ReportParameterDocument(1,boundDocument.Parameters.Select(p=>p with{
                    Bindings=httpCascade.Targets.Select(t=>t.Target).Where(t=>string.Equals(t.Binding.SqlParameter,
                        p.Bindings.Single().SqlParameter,StringComparison.OrdinalIgnoreCase)).Select(t=>t.Binding).ToArray()}).ToArray());
                var httpDraftOptions=await IndependentPost<ReportParameterLookupPage>("Draft/Options",
                    new IndependentDraftOptionsQuery(httpCascade.DraftGuid,httpCascadeDoc,childParameter.Id,independentParents,1,"نهایی"));
                Assert.Equal(new ReportParameterOption("105","پروژه نهایی"),Assert.Single(httpDraftOptions.Options));
                await IndependentDenied("Draft/Options",new IndependentDraftOptionsQuery(httpCascade.DraftGuid,httpCascadeDoc,
                    childParameter.Id,ParentInputs("5","2")));
                var httpSamples=CascadeInputs("5","105");
                Assert.True((await IndependentPost<IndependentReportDraftValidation>("Draft/Validate",
                    new IndependentDraftValidateCommand(httpCascade.DraftGuid,httpCascadeDoc,httpSamples))).MetadataVerified);
                var httpCascadeSaved=await IndependentPost<IndependentReportDraftSaved>("Create",
                    new IndependentReportCreateCommand(httpCascade.DraftGuid,"گزارش وابسته HTTP",httpCascadeDoc,httpSamples));
                var httpCascadeDefinition=await IndependentPost<IndependentReportSavedDefinition>("Definition",new IndependentReportDefinitionQuery(httpCascadeSaved.Guid));
                Assert.Equal(httpCascadeDoc.Parameters.SelectMany(p=>p.Bindings).ToArray(),
                    httpCascadeDefinition.Parameters.Parameters.SelectMany(p=>p.Bindings).ToArray());
                Assert.False(httpCascadeDefinition.MetadataVerified);
                var httpStored=await db.IndependentReportDesign.AsNoTracking().SingleAsync(d=>d.GUID==httpCascadeSaved.Guid);
                Assert.Equal(JsonSerializer.Serialize(httpCascadeDoc,new JsonSerializerOptions(JsonSerializerDefaults.Web)),httpStored.ParameterJson);
                Assert.Equal(httpDraftOptions.Options.ToArray(),(await IndependentPost<ReportParameterLookupPage>("Options",
                    new IndependentReportOptionsQuery(httpCascadeSaved.Guid,childParameter.Id,independentParents,1,"نهایی"))).Options.ToArray());
                var httpCascadePreview=await IndependentPost<IndependentReportPreview>("Preview",new IndependentReportPreviewQuery(httpCascadeSaved.Guid,httpSamples));
                Assert.Equal(httpCascade.Manifest.Datasets.Select(d=>d.DatasetGuid),httpCascadePreview.Datasets.Select(d=>d.DatasetGuid));
                Assert.All(httpCascadePreview.Datasets,d=>Assert.Equal("105",Assert.Single(Assert.Single(d.Rows))));
                Assert.All((await IndependentPost<IndependentReportPreview>("Preview",new IndependentReportPreviewQuery(httpCascadeSaved.Guid,
                    CascadeInputs("6","100","2")))).Datasets,d=>Assert.Equal("100",Assert.Single(Assert.Single(d.Rows))));
                await IndependentDenied("Preview",new IndependentReportPreviewQuery(httpCascadeSaved.Guid,CascadeInputs("5","900")));

                async Task DenyIndependentScope()
                {
                    await IndependentDenied("Draft/QuerySourceInputs",independentInputsRequest);
                    await IndependentDenied("Draft/QuerySourceColumns",independentColumnsRequest);
                    await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest);
                    await IndependentDenied("Draft/Read",new IndependentDraftReadQuery(httpDraft.DraftGuid));
                    await IndependentDenied("Draft/Discard",new IndependentDraftDiscardCommand(httpDraft.DraftGuid));
                    await IndependentDenied("Create",new IndependentReportCreateCommand(httpDraft.DraftGuid,"غیرمجاز",httpDocument));
                    await IndependentDenied("Definition",new IndependentReportDefinitionQuery(httpSaved.Guid));
                    await IndependentDenied("Options",new IndependentReportOptionsQuery(httpCascadeSaved.Guid,childParameter.Id,independentParents));
                    await IndependentDenied("Preview",new IndependentReportPreviewQuery(httpSaved.Guid));
                }
                config["Report:DemoOrganizationGuid"]=otherOrg.ToString();
                try{await DenyIndependentScope();}
                finally{config["Report:DemoOrganizationGuid"]=org.ToString();}
                config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                try{await DenyIndependentScope();}
                finally{http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");config["Report:CustomQueryAuthorRoles:1"]=null;}
                Assert.Equal(httpReportCount+2,await db.IndependentReportDesign.CountAsync());
                fkGrants[0].IsDelete=true;await db.SaveChangesAsync();
                try
                {
                    await IndependentDenied("Draft/Read",new IndependentDraftReadQuery(httpDraft.DraftGuid));
                    await IndependentDenied("Definition",new IndependentReportDefinitionQuery(httpSaved.Guid));
                    await IndependentDenied("Preview",new IndependentReportPreviewQuery(httpSaved.Guid));
                }
                finally{fkGrants[0].IsDelete=false;await db.SaveChangesAsync();}
                config["Report:EnableIndependentDatasetDesigns"]="false";
                try
                {
                    await IndependentDenied("Draft/Capture",new IndependentDraftCaptureCommand(independentManifest));
                    await IndependentDenied("List",new IndependentReportListQuery());
                    await IndependentDenied("Definition",new IndependentReportDefinitionQuery(httpSaved.Guid));
                }
                finally{config["Report:EnableIndependentDatasetDesigns"]="true";}
                Assert.True(await IndependentPost<bool>("Draft/Discard",new IndependentDraftDiscardCommand(httpDraft.DraftGuid)));
                Assert.True(await IndependentPost<bool>("Draft/Discard",new IndependentDraftDiscardCommand(httpCascade.DraftGuid)));
                await IndependentDenied("Draft/QuerySourceInputs",independentInputsRequest);
                await IndependentDenied("Draft/QuerySourceColumns",independentColumnsRequest);
                await IndependentDenied("Draft/BoundQuerySourceColumns",independentBoundRequest);
                await IndependentDenied("Draft/Read",new IndependentDraftReadQuery(httpDraft.DraftGuid));
                Assert.All((await IndependentPost<IndependentReportPreview>("Preview",new IndependentReportPreviewQuery(httpSaved.Guid))).Datasets,
                    d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                // The independent gate must not change existing profile behavior.
                config["Report:EnableIndependentDatasetLookups"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentOptions.SavedOptions(independentCascadeSaved.Guid,regionParameter.Id,1));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(independentCascadeSaved.Guid,CascadeInputs("5","105")));
                Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(boundProfile.Guid,CascadeInputs("5","105"))).Rows)));
                config["Report:EnableIndependentDatasetDesigns"]="false";
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentResolver.Reopen(independentResolved.Identity));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreview.Preview(savedIndependent.Guid,chosenOne));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.List(1));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentStore.Open(savedIndependent.Guid,independentInputs));
                await Assert.ThrowsAsync<ServiceExeption>(()=>independentPreflight.Verify(independentResolved.Identity,independentDocument,null));
                Assert.Equal("105",Assert.Single(Assert.Single((await profiles.Preview(savedViewProfile.Guid,null)).Rows)));
                if(extended)
                {
                    // All negative tests above ran with their original feature gates. Re-enable
                    // independent authoring only for this disposable extended browser session.
                    config["Report:EnableIndependentDatasetDesigns"]="true";
                    config["Report:EnableIndependentDatasetLookups"]="true";
                    try
                    {
                        var independentBrowserAccess=await IndependentAccess();
                        Assert.True(independentBrowserAccess.CanUseIndependentReports&&independentBrowserAccess.CanUseIndependentLookups&&
                            independentBrowserAccess.CanDesign&&independentBrowserAccess.CanCompose&&
                            independentBrowserAccess.CanUseTableOptions&&independentBrowserAccess.CanUseParameterCascades&&
                            independentBrowserAccess.CanUseQueryOptions&&independentBrowserAccess.CanUseQueryInputBindings);
                        var browserCascade=await IndependentPost<IndependentReportSavedDefinition>("Definition",
                            new IndependentReportDefinitionQuery(httpCascadeSaved.Guid));
                        var browserMixed=await IndependentPost<IndependentReportSavedDefinition>("Definition",
                            new IndependentReportDefinitionQuery(httpSaved.Guid));
                        Assert.Equal(catalog.GUID,browserCascade.CatalogGuid);
                        Assert.Equal(catalog.GUID,browserMixed.CatalogGuid);
                        Assert.Equal(2,browserCascade.Manifest.Datasets.Count);
                        Assert.All(browserCascade.Manifest.Datasets,d=>Assert.Equal(cascadeDesign.Guid,d.DesignGuid));
                        Assert.Equal(3,browserMixed.Manifest.Datasets.Count);
                        Assert.Contains(browserMixed.Manifest.Datasets,d=>d.SourceKind=="query");
                        Assert.Contains(browserMixed.Manifest.Datasets,d=>d.SourceKind=="composition");
                        Assert.All((await IndependentPost<IndependentReportPreview>("Preview",
                            new IndependentReportPreviewQuery(browserCascade.Guid,CascadeInputs("5","105")))).Datasets,
                            d=>Assert.Equal("105",Assert.Single(Assert.Single(d.Rows))));
                        Assert.All((await IndependentPost<IndependentReportPreview>("Preview",
                            new IndependentReportPreviewQuery(browserMixed.Guid))).Datasets,
                            d=>Assert.Equal("1",Assert.Single(Assert.Single(d.Rows))));
                        // Opt-in layout journey uses a separate report; do not mutate the existing
                        // independent browser seeds or expose fixture access outside the handshake.
                        object? layoutFixture=null;
                        object? exportFixture=null;
                        object? pivotFixture=null;
                        if(layoutBrowser)
                        {
                            Assert.False((await IndependentAccess()).CanUseIndependentTableLayouts);
                            config["Report:EnableIndependentTableLayouts"]="true";
                            config["Report:EnableTableFooterDatasetTotals"]="true";
                            Assert.True((await IndependentAccess()).CanUseIndependentTableLayouts);
                            var browserLayout=await independentStore.Create("گزارش پذیرش طراحی جدول",
                                wideSaved.Identity,wideSaved.Parameters,null);
                            Assert.NotEqual(wideSaved.Guid,browserLayout.Guid);
                            var layoutDefinition=await IndependentPost<IndependentReportSavedDefinition>("Definition",
                                new IndependentReportDefinitionQuery(browserLayout.Guid));
                            Assert.Equal(new[]{wideQuery.DatasetGuid,wideJoin.DatasetGuid},layoutDefinition.Manifest.Datasets.Select(d=>d.DatasetGuid));
                            var layoutOpenRequest=new IndependentLayoutOpenQuery(browserLayout.Guid);
                            var layoutPreviewRequest=new IndependentLayoutPreviewQuery(browserLayout.Guid);
                            var layoutState=await IndependentPost<IndependentLayoutState>("Layout/Open",layoutOpenRequest);
                            Assert.Null(layoutState.RevisionGuid);Assert.Null(layoutState.Document);
                            var layoutSample=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",layoutPreviewRequest);
                            Assert.Null(layoutSample.RevisionGuid);Assert.Empty(layoutSample.Tables);
                            Assert.All(layoutSample.Preview.Datasets,d=>{Assert.True(d.HasMore);Assert.Equal(100,d.Rows.Count);});
                            Assert.All(layoutSample.Preview.Datasets[0].Rows,row=>Assert.Equal(new[]{"1","12.34"},row));
                            Assert.All(layoutSample.Preview.Datasets[1].Rows,row=>Assert.Equal(new string?[]{"12.34",null},row));
                            // Establish the exact complete totals independently of the capped sample.
                            var layoutTotals=await independentPreview.EvaluateDatasetFooters(browserLayout.Guid,null,wideFooters);
                            Assert.Equal(new string?[]{"1283.36",null,"104"},layoutTotals.Tables[0].Cells.Select(cell=>cell.Value));
                            Assert.Equal(new[]{"104","1283.36","104"},layoutTotals.Tables[1].Cells.Select(cell=>cell.Value));
                            var layoutAlternate=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",
                                layoutPreviewRequest with{Inputs=new[]{new ReportParameterInput(rightDecimal.Id,new("value",new[]{"0.1"}))}});
                            Assert.All(layoutAlternate.Preview.Datasets[1].Rows,row=>Assert.Equal(new[]{"12.34","12.34"},row));
                            var layoutEmpty=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",
                                layoutPreviewRequest with{Inputs=new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))}});
                            Assert.All(layoutEmpty.Preview.Datasets,d=>{Assert.Empty(d.Rows);Assert.False(d.HasMore);});
                            config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                            http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                            try
                            {
                                await IndependentDenied("Layout/Open",layoutOpenRequest);
                                await IndependentDenied("Layout/Preview",layoutPreviewRequest);
                            }
                            finally
                            {
                                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");
                                config["Report:CustomQueryAuthorRoles:1"]=null;
                            }
                            if(printBrowser)
                            {
                                // Only this disposable HTTP host may enable the production print services.
                                var fontRequest=new IndependentPrintFontListQuery(browserLayout.Guid);
                                var previewRequest=new IndependentPrintPdfPreviewQuery(browserLayout.Guid,null,null);
                                await IndependentDenied("Print/Fonts",fontRequest);
                                await IndependentDenied("Print/PdfPreview",previewRequest);
                                config["Report:EnableIndependentPrintSettings"]="true";
                                config["Report:EnableIndependentPrintPdfPreview"]="true";
                                config["ReportExport:Pdf:Enabled"]="true";
                                var font=Assert.Single((await IndependentPost<IndependentPrintFontCatalog>("Print/Fonts",fontRequest)).Fonts);
                                Assert.True(font.BuiltIn&&font.HasBold);
                                Assert.Equal("vazirmatn",font.Reference.FamilyId);
                                var fontPreview=await IndependentPost<IndependentPrintFontPreview>("Print/FontPreview",
                                    new IndependentPrintFontPreviewQuery(browserLayout.Guid,font.Reference));
                                Assert.Equal(font.Reference,fontPreview.Reference);
                                Assert.Equal("woff2",fontPreview.RegularFormat);
                                Assert.Equal("woff2",fontPreview.BoldFormat);
                                Assert.True(Convert.FromBase64String(fontPreview.RegularBase64).AsSpan(0,4).SequenceEqual("wOF2"u8));
                                var printed=await IndependentPost<IndependentPrintPdfPreviewResult>("Print/PdfPreview",previewRequest with{
                                    Settings=IndependentPrintSettingsContract.Default with{Font=font.Reference,Paper="A5",Orientation="portrait"}});
                                Assert.Equal(browserLayout.Guid,printed.ReportGuid);
                                Assert.Null(printed.RevisionGuid);Assert.True(printed.SampleOnly);
                                var bytes=Convert.FromBase64String(printed.PdfBase64);
                                Assert.True(bytes.Length>1024&&bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8));
                                Assert.Null((await IndependentPost<IndependentLayoutState>("Layout/Open",layoutOpenRequest)).RevisionGuid);
                            }
                            layoutFixture=new{
                                reportGuid=browserLayout.Guid,reportName=browserLayout.Name,
                                queryDatasetGuid=wideQuery.DatasetGuid,compositionDatasetGuid=wideJoin.DatasetGuid,
                                sharedParameterId=sharedDecimal.Id,rightParameterId=rightDecimal.Id,
                                sampleLimit=100,completeRowCount=104,decimalValue="12.34",completeSum="1283.36",visibleSum="1234",
                                alternateRight="0.1",emptyShared="13"
                            };
                        }
                        if(pivotBrowser)
                        {
                            // Separate report; no mutation of the layout/print or export fixtures.
                            var browserPivot=await independentStore.Create("گزارش پذیرش جدول متقاطع",
                                wideSaved.Identity,wideSaved.Parameters,null);
                            var pivotSchema=browserPivot.Schemas.Single(s=>s.DatasetGuid==wideQuery.DatasetGuid);
                            var pivotCount=new ReportPivotMeasure(Guid.NewGuid(),"تعداد","countRows");
                            var pivotSum=new ReportPivotMeasure(Guid.NewGuid(),"جمع","sum",TableLayoutField.From(pivotSchema.Columns[^1]));
                            var pivotFormula=new ReportPivotMeasure(Guid.NewGuid(),"میانگین ترکیبی","formula",
                                Formula:new("divide",Left:new("measure",MeasureGuid:pivotSum.MeasureGuid),
                                    Right:new("measure",MeasureGuid:pivotCount.MeasureGuid)));
                            var pivotDefinition=new ReportAdvancedPivotDefinition(2,pivotSchema.DatasetGuid,
                                new[]{TableLayoutField.From(pivotSchema.Columns[0])},new[]{TableLayoutField.From(pivotSchema.Columns[^1])},
                                new[]{pivotCount,pivotSum,pivotFormula}){RowSubtotals=true};
                            var pivotSave=new IndependentPivotSaveCommand(browserPivot.Guid,null,new[]{pivotDefinition});
                            await IndependentDenied("Pivot/Save",pivotSave);
                            config["Report:EnableIndependentPivotPreview"]="true";
                            var pivotBefore=await IndependentPost<IndependentLayoutState>("Layout/Open",new IndependentLayoutOpenQuery(browserPivot.Guid));
                            Assert.Null(pivotBefore.RevisionGuid);
                            var pivotSaved=await IndependentPost<IndependentLayoutState>("Pivot/Save",pivotSave);
                            Assert.NotNull(pivotSaved.RevisionGuid);
                            Assert.Equal(pivotFormula,Assert.Single(pivotSaved.Document!.Pivots!).Measures[^1]);
                            var pivotRequest=new IndependentSavedPivotPreviewQuery(browserPivot.Guid,pivotSaved.RevisionGuid!.Value,pivotSchema.DatasetGuid);
                            var pivotResult=await IndependentPost<IndependentSavedPivotPreview>("Pivot/SavedPreview",pivotRequest);
                            Assert.Equal(browserPivot.Guid,pivotResult.ReportGuid);
                            Assert.Equal(pivotSaved.RevisionGuid,pivotResult.RevisionGuid);
                            Assert.Equal(104,pivotResult.Result.SourceRows);
                            Assert.Equal(new[]{"104","1283.36","12.34"},pivotResult.Result.GrandTotals.ToArray());
                            // RPT-52A: executing the report itself must include the saved Pivot,
                            // not just a detached authoring endpoint or a visual-layout block.
                            var pivotReportOutput=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",
                                new IndependentLayoutPreviewQuery(browserPivot.Guid));
                            Assert.Equal(pivotSaved.RevisionGuid,pivotReportOutput.RevisionGuid);
                            Assert.Null(pivotReportOutput.VisualLayout);
                            var pivotInReport=Assert.Single(pivotReportOutput.Pivots!);
                            Assert.Equal(pivotSchema.DatasetGuid,pivotInReport.Definition.DatasetGuid);
                            Assert.Equal(pivotResult.Result.SourceRows,pivotInReport.Result.SourceRows);
                            Assert.Equal(pivotResult.Result.GrandTotals.ToArray(),pivotInReport.Result.GrandTotals.ToArray());

                            var pivotCsv=IndependentPivotCsv.Render(pivotResult);
                            Assert.Equal(new byte[]{0xef,0xbb,0xbf},pivotCsv.Take(3).ToArray());
                            var pivotCsvText=System.Text.Encoding.UTF8.GetString(pivotCsv,3,pivotCsv.Length-3);
                            Assert.Contains("میانگین ترکیبی",pivotCsvText);
                            Assert.EndsWith("\"104\",\"1283.36\",\"12.34\"\r\n",pivotCsvText);
                            void AssertPivotWorkbook(IndependentSavedPivotPreview savedPivot,IReadOnlyList<string?> expectedTotals)
                            {
                                using var workbookBytes=new MemoryStream(IndependentPivotExcel.Render(savedPivot));
                                using var workbookZip=new System.IO.Compression.ZipArchive(workbookBytes,System.IO.Compression.ZipArchiveMode.Read);
                                using var pivotSheet=workbookZip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
                                var pivotXml=System.Xml.Linq.XDocument.Load(pivotSheet);
                                System.Xml.Linq.XNamespace pivotNs="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                                Assert.Empty(pivotXml.Descendants(pivotNs+"f"));
                                Assert.Equal("1",(string?)pivotXml.Descendants(pivotNs+"sheetView").Single().Attribute("rightToLeft"));
                                var pivotTotals=pivotXml.Descendants(pivotNs+"row").Last().Elements(pivotNs+"c").TakeLast(expectedTotals.Count)
                                    .Select(c=>c.Element(pivotNs+"v")?.Value??c.Element(pivotNs+"is")?.Element(pivotNs+"t")?.Value).ToArray();
                                Assert.Equal(expectedTotals.ToArray(),pivotTotals);
                            }
                            AssertPivotWorkbook(pivotResult,new[]{"104","1283.36","12.34"});
                            var pivotPrint=IndependentPivotPdf.Build(pivotResult);
                            var pivotPrintTotals=pivotPrint.Datasets.SelectMany(b=>Assert.Single(b.Footer!.Summaries).Cells.Skip(2).Select(c=>c.Text)).ToArray();
                            Assert.Equal(new[]{"104","1283.36","12.34"},pivotPrintTotals.TakeLast(3).ToArray());
                            Assert.All(pivotPrint.Datasets,b=>Assert.Equal(104,Assert.Single(b.Footer!.Summaries).RowCount));
                            var pivotEmpty=await IndependentPost<IndependentSavedPivotPreview>("Pivot/SavedPreview",pivotRequest with{
                                Inputs=new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))}});
                            Assert.Equal(0,pivotEmpty.Result.SourceRows);
                            Assert.Equal(new string?[]{"0",null,null},pivotEmpty.Result.GrandTotals.ToArray());
                            var emptyPivotCsv=System.Text.Encoding.UTF8.GetString(IndependentPivotCsv.Render(pivotEmpty));
                            Assert.EndsWith("\"جمع کل\",\"\",\"0\",\"\",\"\"\r\n",emptyPivotCsv);
                            AssertPivotWorkbook(pivotEmpty,new string?[]{"0",null,null});
                            var pivotPrintEmpty=Assert.Single(IndependentPivotPdf.Build(pivotEmpty).Datasets);
                            Assert.Empty(pivotPrintEmpty.Rows);
                            Assert.Equal(new[]{"0","NULL","NULL"},Assert.Single(pivotPrintEmpty.Footer!.Summaries).Cells.Skip(2).Select(c=>c.Text).ToArray());
                            await IndependentDenied("Pivot/SavedPreview",pivotRequest with{ExpectedRevisionGuid=Guid.NewGuid()});
                            await IndependentDenied("Pivot/Save",pivotSave);
                            await IndependentDenied("Pivot/SavedPreview",new{reportGuid=browserPivot.Guid,datasetGuid=pivotSchema.DatasetGuid});
                            await IndependentDenied("Pivot/SavedPreview",new{reportGuid=browserPivot.Guid,datasetGuid=pivotSchema.DatasetGuid,
                                expectedRevisionGuid=pivotSaved.RevisionGuid,definition=pivotDefinition});
                            config["Report:CustomQueryAuthorRoles:1"]=otherAuthor.ToString();
                            http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","102");
                            try{await IndependentDenied("Pivot/SavedPreview",pivotRequest);}
                            finally
                            {
                                http.DefaultRequestHeaders.Remove("UserRole");http.DefaultRequestHeaders.Add("UserRole","101");
                                config["Report:CustomQueryAuthorRoles:1"]=null;
                            }
                            if(browserExports!=null&&printBrowser)
                                await browserExports.VerifyPivotDownloads(app.Urls.Single(),config,browserPivot.Guid,
                                    pivotSaved.RevisionGuid!.Value,pivotSchema.DatasetGuid,sharedDecimal.Id);
                            // The browser starts with an empty pivot list and an observed revision.
                            var pivotCleared=await IndependentPost<IndependentLayoutState>("Pivot/Save",
                                new IndependentPivotSaveCommand(browserPivot.Guid,pivotSaved.RevisionGuid,Array.Empty<ReportAdvancedPivotDefinition>()));
                            Assert.NotNull(pivotCleared.RevisionGuid);Assert.Null(pivotCleared.Document!.Pivots);
                            await IndependentDenied("Pivot/SavedPreview",pivotRequest);
                            pivotFixture=new{reportGuid=browserPivot.Guid,initialRevisionGuid=pivotCleared.RevisionGuid,
                                datasetGuid=pivotSchema.DatasetGuid,sharedParameterId=sharedDecimal.Id,
                                emptyShared="13",completeRowCount=104,completeSum="1283.36",decimalValue="12.34",
                                exportHttpVerified=browserExports!=null&&printBrowser,exportBrowserEnabled=pivotExportBrowser};
                        }
                        // RPT-38j: a separate SQL-backed report for the small paired browser
                        // handshake. The existing signed-pivot flag identifies that handshake,
                        // not an application feature flag. Never enable expressions in production.
                        object? expressionFixture=null;
                        if(pivotExportBrowser)
                        {
                            var browserExpression=await independentStore.Create("گزارش پذیرش فرمول",
                                wideSaved.Identity,wideSaved.Parameters,null);
                            var browserExpressionSchema=browserExpression.Schemas.Single(s=>s.DatasetGuid==wideQuery.DatasetGuid);
                            var browserExpressionField=TableLayoutField.From(browserExpressionSchema.Columns[^1]);
                            var browserExpressionCount=new LayoutExpressionBinding(Guid.NewGuid(),"aggregate",Operation:"countRows");
                            var browserExpressionSum=new LayoutExpressionBinding(Guid.NewGuid(),"aggregate",browserExpressionField,Operation:"sum");
                            var browserExpressionProgram=new LayoutExpressionProgram(1,browserExpressionSchema.DatasetGuid,"dataset",
                                new[]{browserExpressionCount,browserExpressionSum},new[]{
                                    new LayoutExpressionDefinition(Guid.NewGuid(),"تعداد","number",new("reference",ReferenceGuid:browserExpressionCount.SymbolGuid)),
                                    new LayoutExpressionDefinition(Guid.NewGuid(),"جمع","number",new("reference",ReferenceGuid:browserExpressionSum.SymbolGuid)),
                                    new LayoutExpressionDefinition(Guid.NewGuid(),"متن ترکیبی","text",new("concat",
                                        Left:new("literal",LiteralType:"text",Literal:"تعداد: "),
                                        Right:new("toText",Left:new("reference",ReferenceGuid:browserExpressionCount.SymbolGuid))))});
                            var expressionTable=wideFooters.Single(r=>r.Table.DatasetGuid==browserExpressionSchema.DatasetGuid).Table;
                            var expressionStart=await layoutStore.Save(browserExpression.Guid,null,new(1,new[]{new IndependentTableDesign(expressionTable)}),null);
                            var expressionCatalogRequest=new IndependentExpressionCatalogQuery(browserExpression.Guid,browserExpressionSchema.DatasetGuid,"dataset");
                            await IndependentDenied("Expressions/Catalog",expressionCatalogRequest);
                            config["Report:EnableIndependentLayoutExpressions"]="true";
                            var browserExpressionCatalog=await IndependentPost<IndependentExpressionCatalog>("Expressions/Catalog",expressionCatalogRequest);
                            Assert.Equal(browserExpression.Guid,browserExpressionCatalog.ReportGuid);
                            Assert.Equal(browserExpressionSchema.DatasetGuid,browserExpressionCatalog.DatasetGuid);
                            Assert.All(browserExpressionCatalog.Fields,f=>Assert.Null(f.ValueType));
                            Assert.Contains("sum",browserExpressionCatalog.Fields[^1].Aggregates);
                            Assert.Contains(browserExpressionCatalog.Parameters,p=>p.ParameterId==sharedDecimal.Id&&p.ValueType=="number");
                            var expressionValidation=await IndependentPost<IndependentExpressionValidation>("Expressions/Validate",
                                new IndependentExpressionValidateQuery(browserExpression.Guid,browserExpressionProgram));
                            Assert.True(expressionValidation.RequiresComplete);
                            var expressionDraft=await IndependentPost<IndependentExpressionPreview>("Expressions/Preview",
                                new IndependentExpressionPreviewQuery(browserExpression.Guid,expressionValidation.Program));
                            Assert.True(expressionDraft.Complete);Assert.Equal(104,expressionDraft.RowsRead);
                            Assert.Equal(new[]{"104","1283.36","تعداد: 104"},expressionDraft.Values.Select(v=>v.Value));
                            var expressionSaved=await IndependentPost<IndependentLayoutState>("Expressions/Save",
                                new IndependentExpressionSaveCommand(browserExpression.Guid,expressionStart.RevisionGuid,new[]{expressionValidation.Program}));
                            Assert.NotNull(expressionSaved.RevisionGuid);Assert.NotEqual(expressionStart.RevisionGuid,expressionSaved.RevisionGuid);
                            Assert.Equal(expressionTable.TableGuid,Assert.Single(expressionSaved.Document!.Tables).Table.TableGuid);
                            var expressionSavedRequest=new IndependentSavedExpressionPreviewQuery(browserExpression.Guid,expressionSaved.RevisionGuid!.Value,
                                browserExpressionSchema.DatasetGuid,"dataset");
                            var expressionExecuted=await IndependentPost<IndependentSavedExpressionPreview>("Expressions/SavedPreview",expressionSavedRequest);
                            Assert.Equal(expressionSaved.RevisionGuid,expressionExecuted.RevisionGuid);
                            Assert.Equal(new[]{"104","1283.36","تعداد: 104"},expressionExecuted.Result.Values.Select(v=>v.Value));
                            var ordinaryExpressionLayout=await IndependentPost<IndependentLayoutPreview>("Layout/Preview",
                                new IndependentLayoutPreviewQuery(browserExpression.Guid));
                            Assert.Equal(expressionSaved.RevisionGuid,ordinaryExpressionLayout.RevisionGuid);
                            var ordinaryExpression=Assert.Single(ordinaryExpressionLayout.Expressions!);
                            Assert.Equal(browserExpressionSchema.DatasetGuid,ordinaryExpression.DatasetGuid);
                            Assert.Equal(new[]{"تعداد","جمع","متن ترکیبی"},ordinaryExpression.Columns.Select(v=>v.Label));
                            Assert.Equal(new[]{"104","1283.36","تعداد: 104"},ordinaryExpression.Values.Select(v=>v.Value));
                            Assert.Equal(expressionTable.TableGuid,Assert.Single(ordinaryExpressionLayout.Tables).Header.Layout.TableGuid);
                            await IndependentDenied("Expressions/Save",new IndependentExpressionSaveCommand(browserExpression.Guid,expressionStart.RevisionGuid,Array.Empty<LayoutExpressionProgram>()));
                            await IndependentDenied("Expressions/SavedPreview",expressionSavedRequest with{ExpectedRevisionGuid=expressionStart.RevisionGuid});
                            var expressionFiltered=await IndependentPost<IndependentSavedExpressionPreview>("Expressions/SavedPreview",expressionSavedRequest with{
                                Inputs=new[]{new ReportParameterInput(sharedDecimal.Id,new("value",new[]{"13"}))}});
                            Assert.Equal(0,expressionFiltered.Result.RowsRead);
                            Assert.Equal(new string?[]{"0",null,"تعداد: 0"},expressionFiltered.Result.Values.Select(v=>v.Value));
                            var expressionCleared=await IndependentPost<IndependentLayoutState>("Expressions/Save",
                                new IndependentExpressionSaveCommand(browserExpression.Guid,expressionSaved.RevisionGuid,Array.Empty<LayoutExpressionProgram>()));
                            Assert.NotNull(expressionCleared.RevisionGuid);Assert.Null(expressionCleared.Document!.Expressions);
                            Assert.Equal(expressionTable.TableGuid,Assert.Single(expressionCleared.Document.Tables).Table.TableGuid);
                            await IndependentDenied("Expressions/SavedPreview",expressionSavedRequest);
                            expressionFixture=new{reportGuid=browserExpression.Guid,initialRevisionGuid=expressionCleared.RevisionGuid,
                                datasetGuid=browserExpressionSchema.DatasetGuid,sharedParameterId=sharedDecimal.Id,tableGuid=expressionTable.TableGuid,
                                completeRowCount=104,completeSum="1283.36",decimalValue="12.34",sampleLimit=100,emptyShared="13",httpVerified=true};
                        }
                        if(browserExports!=null)
                        {
                            // Separate report: layout/print journeys may mutate their own revisions.
                            var browserExport=await independentStore.Create("گزارش پذیرش خروجی غیرهم‌زمان",
                                wideSaved.Identity,wideSaved.Parameters,null);
                            var exportLayout=await layoutStore.Save(browserExport.Guid,null,
                                new(1,Array.Empty<IndependentTableDesign>()),null);
                            if(exportLoad)
                            {
                                // Only at the end of the paired backend fixture, after all
                                // 104-row baseline assertions. The Angular fixture stays small.
                                await source.ExecuteAsync("""
                                    WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n))
                                    INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted)
                                    SELECT 20000+a.n*1000+b.n*100+c.n*10+d.n,1.23,99,@org,0
                                    FROM digits a CROSS JOIN digits b CROSS JOIN digits c CROSS JOIN digits d;
                                    WITH digits(n) AS (SELECT n FROM (VALUES(0),(1),(2),(3),(4),(5),(6),(7),(8),(9)) d(n))
                                    INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted)
                                    SELECT 40000+a.n*100+b.n*10+c.n,12.34,99,@org,0
                                    FROM digits a CROSS JOIN digits b CROSS JOIN digits c;
                                    INSERT dbo.LabRows(Id,Score,Secret,OrgLocationGUID,IsDeleted) VALUES
                                        (50000,999.99,99,@other,0),(50001,999.99,99,@org,1);
                                    """,new{org,other=Guid.NewGuid()});
                                Assert.Equal(11104,await source.ExecuteScalarAsync<int>(
                                    "SELECT COUNT(*) FROM dbo.LabRows WHERE OrgLocationGUID=@org AND IsDeleted=0 AND Score>=0.1",new{org}));
                            }
                            browserExports.Enable(config);
                            if(exportLoad)config["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]="200";
                            exportFixture=await browserExports.Prepare(app.Urls.Single(),browserExport.Guid,exportLayout.RevisionGuid);
                        }
                        // The signed caller and authoritative membership are fixture-only.
                        // Keep the new gate enabled only for the small browser handshake.
                        IndependentExportBrowserFixture.SetPivotDownloadGate(config,pivotExportBrowser);
                        // Only the isolated, signed browser acceptance opts in to visual output.
                        if(pivotExportBrowser)config["Report:EnableIndependentVisualLayout"]="true";
                        // Manual browsing uses the same restricted-login/sample database and
                        // real services, not mock report results. Keep production and CI gates intact.
                        if(manualDesigner)
                        {
                            config["Report:EnableIndependentLayoutExpressions"]="true";
                            config["Report:EnableIndependentVisualLayout"]="true";
                            config["Report:EnableIndependentStreaming"]="true";
                        }
                        // Publish only semantic identities and known disposable test values.
                        await HoldBrowser(new{baseUrl=app.Urls.Single(),catalogGuid=catalog.GUID,
                            designGuid=cascadeDesign.Guid,profileGuid=boundProfile.Guid,queryGuid=areaLookupQuery.QueryGuid,
                            revisionGuid=areaLookupQuery.RevisionGuid,regionId=regionParameter.Id,areaId=boundArea.Id,childId=childParameter.Id,scalars,view=new{designGuid=viewDesign.Guid,tableSource=viewSource,selected="105",label="پروژه نهایی",search="نهایی"},
                            foreignKeys=new{cases=relations,source=fkDestination,sourceLabel=fkSuggestion.SourceLabel,valueLabel=fkSuggestion.ValueLabel,emptyDesignGuid=fkNextDesign.Guid},
                            independent=new{
                                cascadeReportGuid=browserCascade.Guid,cascadeReportName=browserCascade.Name,
                                cascadeDesignGuid=cascadeDesign.Guid,
                                mixedReportGuid=browserMixed.Guid,mixedReportName=browserMixed.Name,
                                mixedSources=browserMixed.Manifest.Datasets.Select(d=>new{d.Label,d.SourceKind,d.DesignGuid}).ToArray(),
                                first=new{region="1",area="5",child="105"},
                                alternate=new{region="2",area="6",child="100"},
                                deniedChild="900"
                            },layout=layoutFixture,printEnabled=printBrowser,exports=exportFixture,pivot=pivotFixture,expressions=expressionFixture,
                            exportLoad=exportLoad?new{processId=Environment.ProcessId,minimumParameterId=sharedDecimal.Id,rightParameterId=rightDecimal.Id,
                                spreadsheetRowsPerDataset=11104,pdfRowsPerDataset=1104,concurrent=exportConcurrent}:null});
                    }
                    finally
                    {
                        IndependentExportBrowserFixture.SetPivotDownloadGate(config,false);
                        if(browserExports!=null)await app.StopAsync();
                        if(printBrowser)
                        {
                            config["Report:EnableIndependentPrintSettings"]="false";
                            config["Report:EnableIndependentPrintPdfPreview"]="false";
                            config["ReportExport:Pdf:Enabled"]="false";
                        }
                        if(pivotExportBrowser||manualDesigner)
                        {
                            config["Report:EnableIndependentLayoutExpressions"]="false";
                            config["Report:EnableIndependentVisualLayout"]="false";
                        }
                        if(pivotBrowser)config["Report:EnableIndependentPivotPreview"]="false";
                        if(layoutBrowser)
                        {
                            config["Report:EnableIndependentTableLayouts"]="false";
                            config["Report:EnableTableFooterDatasetTotals"]="false";
                        }
                        config["Report:EnableIndependentDatasetLookups"]="false";
                        config["Report:EnableIndependentDatasetDesigns"]="false";
                    }
                }
                await app.StopAsync();
            }
        }
        finally
        {
            try{await db.Database.EnsureDeletedAsync();}
            finally{if(loginCreated)await masterConnection.ExecuteAsync("DROP LOGIN "+principal);}
        }
    }
    private sealed class StreamingRendererTestAccess(IndependentExportOwner owner):IIndependentExportAccess
    {
        public int Calls{get;private set;}
        public int DenyAt{get;set;}=int.MaxValue;
        public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            Assert.Equal(IndependentExportAccessOperation.Execute,operation);
            request.RequireOwner(owner);
            if(++Calls>=DenyAt)throw new ServiceExeption("fixture access revoked");
            return Task.CompletedTask;
        }
    }

    private sealed class EmptyExportAccessor:IHttpContextAccessor
    {
        public HttpContext? HttpContext{get;set;}
    }
    private sealed class ExportIdentityFixture(IndependentExportOwner current):IIndependentExportIdentityAuthority
    {
        public int Calls{get;private set;}
        public int DenyAt{get;set;}=int.MaxValue;
        public Task<IndependentExportOwner?> ResolveCurrent(IndependentExportOwner requested,
            IndependentExportAccessOperation operation,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IndependentExportOwner?>(++Calls<DenyAt&&requested==current?current:null);
        }
    }

}
