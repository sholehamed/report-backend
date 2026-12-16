using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Application.Core.Report_core.Queries;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

// Test assembly only. Never register this membership authority or control
// route in the application. The SQL, pinning, worker and renderers are real.
internal sealed class IndependentExportBrowserFixture(Guid role,Guid organization,bool concurrent=false):IDisposable,IIndependentExportIdentityAuthority
{
    private const string Issuer="report-export-browser-fixture";
    private const string Audience="report-export-browser-fixture-client";
    private readonly SymmetricSecurityKey key=new(RandomNumberGenerator.GetBytes(32));
    private readonly string root=Directory.CreateTempSubdirectory("report-browser-exports-").FullName;
    public IndependentExportOwner Owner{get;}=new(Guid.NewGuid(),role,organization);
    private sealed class Caller(IHttpContextAccessor accessor):IIndependentExportAuthenticatedCaller
    {
        public Task<IndependentExportOwner?> Resolve(CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(ReadOwner(accessor.HttpContext?.User));
        }
    }

    private static IndependentExportOwner? ReadOwner(ClaimsPrincipal? principal)
    {
        if(principal?.Identity?.IsAuthenticated!=true)return null;
        Guid Read(string name)
        {
            var claims=principal.FindAll(name).ToArray();
            return claims.Length==1&&Guid.TryParse(claims[0].Value,out var id)?id:Guid.Empty;
        }
        var user=Read("fixture_user");var role=Read("fixture_role");var org=Read("fixture_org");
        return user!=Guid.Empty&&role!=Guid.Empty&&org!=Guid.Empty?new(user,role,org):null;
    }

    public Task<IndependentExportOwner?> ResolveCurrent(IndependentExportOwner requested,
        IndependentExportAccessOperation operation,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        return Task.FromResult<IndependentExportOwner?>(requested==Owner?Owner:null);
    }

    public void Register(WebApplicationBuilder builder,DbContextOptions<ApplicationDbContext> options)
    {
        builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>{
            o.MapInboundClaims=false;
            o.TokenValidationParameters=new TokenValidationParameters{
                ValidIssuer=Issuer,ValidAudience=Audience,IssuerSigningKey=key,
                ValidateIssuer=true,ValidateAudience=true,ValidateIssuerSigningKey=true,
                ValidateLifetime=true,RequireExpirationTime=true,RequireSignedTokens=true,ClockSkew=TimeSpan.Zero};
        });
        builder.Services.AddAuthorization();
        builder.Services.AddSingleton<IIndependentExportIdentityAuthority>(this);
        builder.Services.AddScoped<IIndependentExportAuthenticatedCaller>(sp=>new Caller(sp.GetRequiredService<IHttpContextAccessor>()));
        builder.Services.AddIndependentExportJobRuntime(options);
        builder.Services.AddIndependentExportJobHostedProcessing();
        if(concurrent)
        {
            builder.Configuration["ReportExport:Jobs:MaxRunning"]="2";
            builder.Configuration["ReportExport:Jobs:MaxRunningPerOrganization"]="2";
            builder.Configuration["ReportExport:Pdf:MaxConcurrentRenders"]="2";
            // A second independently scoped hosted loop, not a second invocation on the same worker.
            builder.Services.AddSingleton<IHostedService>(sp=>ActivatorUtilities.CreateInstance<IndependentExportJobHostedService>(sp));
        }
    }

    public void Map(WebApplication app,DbContextOptions<ApplicationDbContext> options)
    {
        app.UseAuthentication();
        app.UseAuthorization();
        app.MapIndependentExportJobs();
        app.MapIndependentPivotExports();
        if(concurrent)
        {
            // Disposable fixture-only durable snapshot; never expose job internals to production clients.
            app.MapGet("/Report/IndependentExportJobsFixture/Snapshot",async (HttpContext context,CancellationToken ct)=>{
                context.Response.Headers.CacheControl="no-store";
                if(context.Connection.RemoteIpAddress==null||!IPAddress.IsLoopback(context.Connection.RemoteIpAddress)||
                    ReadOwner(context.User)!=Owner)return Results.NotFound();
                await using var db=new ApplicationDbContext(options,null!);
                var rows=await db.IndependentExportJob.AsNoTracking().Where(j=>j.UserGuid==Owner.User&&j.RoleGuid==Owner.Role&&
                    j.OrganizationGuid==Owner.Organization).Select(j=>new{j.GUID,j.Format,j.Status,j.Attempts}).ToListAsync(ct);
                return Results.Ok(rows);
            });
        }
        // Deterministic queued cancellation before the real hosted worker
        // starts. No request-body identity or arbitrary configuration key.
        app.MapPost("/Report/IndependentExportJobsFixture/StartWorker",(HttpContext context)=>{
            context.Response.Headers.CacheControl="no-store";
            if(context.Connection.RemoteIpAddress==null||!IPAddress.IsLoopback(context.Connection.RemoteIpAddress)||
                ReadOwner(context.User)!=Owner||
                !app.Configuration.GetValue<bool>("ReportExport:Jobs:Http:Enabled"))return Results.NotFound();
            app.Configuration["ReportExport:Jobs:Worker:Enabled"]="true";
            return Results.Ok();
        });
    }

    public void Enable(IConfiguration config)
    {
        foreach(var flag in new[]{"Enabled","Management:Enabled","Http:Enabled","Admission:Enabled","Storage:Enabled",
            "Renderer:Enabled","Spool:Enabled","Spool:Sort:Enabled","StreamingCsv:Enabled","StreamingExcel:Enabled",
            "StreamingPdf:Enabled","StreamingPdf:AssemblyEnabled"})
            config["ReportExport:Jobs:"+flag]="true";
        foreach(var flag in new[]{"EnableIndependentStreaming","EnableIndependentLayoutExport","EnableIndependentTableLayouts",
            "EnableTableFooterDatasetTotals"})
            config["Report:"+flag]="true";
        config["ReportExport:Pdf:Enabled"]="true";
        config["ReportExport:Jobs:Storage:Root"]=Directory.CreateDirectory(Path.Combine(root,"artifacts")).FullName;
        var work=Directory.CreateDirectory(Path.Combine(root,"work")).FullName;
        config["ReportExport:Jobs:Spool:Root"]=work;
        config["ReportExport:Jobs:Renderer:Root"]=work;
        config["ReportExport:Jobs:StreamingPdf:WorkingRoot"]=work;
        config["ReportExport:Jobs:StreamingPdf:MaxRowsPerChunk"]="60";
        config["ReportExport:Jobs:StreamingPdf:PdfUnitePath"]=Environment.GetEnvironmentVariable("REPORT_TEST_PDFUNITE");
        config["ReportExport:Jobs:StreamingPdf:PdfInfoPath"]=Environment.GetEnvironmentVariable("REPORT_TEST_PDFINFO");
        config["ReportExport:Jobs:Worker:Enabled"]="false";
        config["ReportExport:Jobs:Worker:PollSeconds"]="1";
        config["ReportExport:Jobs:Maintenance:Enabled"]="false";
        _=new IndependentPdfPageMerger(config);
    }

    private string Token(IndependentExportOwner owner,bool expired=false)
    {
        var now=DateTime.UtcNow;
        return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(Issuer,Audience,
            new[]{new Claim("fixture_user",owner.User.ToString()),new Claim("fixture_role",owner.Role.ToString()),
                new Claim("fixture_org",owner.Organization.ToString())},
            now.AddMinutes(-10),expired?now.AddMinutes(-1):now.AddMinutes(10),
            new SigningCredentials(key,SecurityAlgorithms.HmacSha256)));
    }

    public async Task<object> Prepare(string baseUrl,Guid report,Guid? revision)
    {
        var token=Token(Owner);var otherToken=Token(Owner with{User=Guid.NewGuid()});var expiredToken=Token(Owner,true);
        const string route="/Report/IndependentExportJobs";
        using var budget=new CancellationTokenSource(TimeSpan.FromSeconds(90));
        var ct=budget.Token;
        using var http=new HttpClient{BaseAddress=new Uri(baseUrl),Timeout=TimeSpan.FromSeconds(35)};
        var body=new IndependentExportEnqueueBody(report,revision,"csv",Guid.NewGuid(),null);
        void Auth(string value)=>http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",value);
        async Task<IndependentExportJobView> Admit()
        {
            using var response=await http.PostAsJsonAsync(route+"/",body,ct);
            response.EnsureSuccessStatusCode();Assert.True(response.Headers.CacheControl?.NoStore);
            return (await response.Content.ReadFromJsonAsync<IndependentExportJobView>(cancellationToken:ct))!;
        }
        Auth(expiredToken);
        using(var response=await http.PostAsJsonAsync(route+"/",body,ct))
            Assert.Equal(HttpStatusCode.Unauthorized,response.StatusCode);
        Auth(token);
        var queued=await Admit();
        Assert.Equal("Queued",queued.Status);Assert.Equal(queued.Id,(await Admit()).Id);
        using(var response=await http.PostAsJsonAsync(route+"/"+queued.Id+"/Cancel",new IndependentExportCancelBody(queued.Revision),ct))
        {
            response.EnsureSuccessStatusCode();
            Assert.Equal("Cancelled",(await response.Content.ReadFromJsonAsync<IndependentExportJobView>(cancellationToken:ct))!.Status);
        }
        Auth(otherToken);
        using(var response=await http.GetAsync(route+"/"+queued.Id,ct))
            Assert.Equal(HttpStatusCode.NotFound,response.StatusCode);
        var history=await http.GetFromJsonAsync<IndependentExportJobHistory>(route+"/History?reportGuid="+report+"&page=1",ct);
        Assert.Empty(history!.Items);
        // Ephemeral signed tokens for the disposable loopback browser only;
        // never serialize signing keys or fixture SQL credentials.
        return new{reportGuid=report,revisionGuid=revision,token,otherToken,expiredToken,cancelledId=queued.Id};
    }

    // Test-host configuration only. Used by preflight and the explicit small
    // browser handshake; never activate this route on the large export fixture.
    public static void SetPivotDownloadGate(IConfiguration config,bool enabled)
    {
        if(enabled&&(!config.GetValue<bool>("Report:EnableIndependentLayoutExport")||
            !config.GetValue<bool>("Report:EnableIndependentTableLayouts")||
            !config.GetValue<bool>("Report:EnableIndependentPivotPreview")||
            !config.GetValue<bool>("Report:EnableTableFooterDatasetTotals")||
            !config.GetValue<bool>("ReportExport:Pdf:Enabled")))
            throw new InvalidOperationException("The isolated pivot download prerequisites are not enabled.");
        config["ReportExport:Pivot:Enabled"]=enabled?"true":"false";
        config["ReportExport:Pivot:Http:Enabled"]=enabled?"true":"false";
    }

    public async Task VerifyPivotDownloads(string baseUrl,IConfiguration config,Guid report,Guid revision,Guid dataset,
        Guid emptyParameter)
    {
        const string route="/Report/IndependentPivotExports/Download";
        var flags=new[]{"ReportExport:Pivot:Enabled","ReportExport:Pivot:Http:Enabled","Report:EnableIndependentLayoutExport"};
        var original=flags.ToDictionary(f=>f,f=>config[f]);
        using var http=new HttpClient{BaseAddress=new Uri(baseUrl),Timeout=TimeSpan.FromSeconds(100)};
        var body=new IndependentPivotExportBody(report,revision,dataset,"csv");
        void Auth(string value)=>http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",value);
        async Task Denied(object request,HttpStatusCode expected)
        {
            using var response=await http.PostAsJsonAsync(route,request);
            Assert.Equal(expected,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Null(response.Content.Headers.ContentDisposition);
        }
        async Task<byte[]> Download(IndependentPivotExportBody request,string mime)
        {
            using var response=await http.PostAsJsonAsync(route,request);
            response.EnsureSuccessStatusCode();
            Assert.True(response.Headers.CacheControl?.NoStore);
            Assert.Equal(mime,response.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment",response.Content.Headers.ContentDisposition?.DispositionType);
            Assert.Contains("pivot-"+report.ToString("N")+"."+request.Format,response.Content.Headers.ContentDisposition!.ToString());
            return await response.Content.ReadAsByteArrayAsync();
        }
        try
        {
            SetPivotDownloadGate(config,false);
            Auth(Token(Owner));
            await Denied(body,HttpStatusCode.NotFound);
            config[flags[2]]="true";
            SetPivotDownloadGate(config,true);
            http.DefaultRequestHeaders.Authorization=null;
            // A demo role header must never substitute for validated identity.
            http.DefaultRequestHeaders.Add("UserRole","101");
            await Denied(body,HttpStatusCode.Unauthorized);
            Auth(Token(Owner,true));
            await Denied(body,HttpStatusCode.Unauthorized);
            Auth(Token(Owner with{User=Guid.NewGuid()}));
            await Denied(body,HttpStatusCode.BadRequest);
            Auth(Token(Owner with{Role=Guid.NewGuid()}));
            await Denied(body,HttpStatusCode.BadRequest);
            Auth(Token(Owner with{Organization=Guid.NewGuid()}));
            await Denied(body,HttpStatusCode.BadRequest);
            Auth(Token(Owner));
            await Denied(body with{ExpectedRevisionGuid=Guid.NewGuid()},HttpStatusCode.BadRequest);
            await Denied(new{reportGuid=report,datasetGuid=dataset,format="csv"},HttpStatusCode.BadRequest);
            await Denied(body with{DatasetGuid=Guid.NewGuid()},HttpStatusCode.BadRequest);
            await Denied(body with{Format="zip"},HttpStatusCode.BadRequest);
            await Denied(new{reportGuid=report,expectedRevisionGuid=revision,datasetGuid=dataset,format="csv",
                rows=new[]{new[]{"forged"}}},HttpStatusCode.BadRequest);
            var csv=System.Text.Encoding.UTF8.GetString(await Download(body,"text/csv"));
            Assert.EndsWith("\"104\",\"1283.36\",\"12.34\"\r\n",csv);
            var empty=System.Text.Encoding.UTF8.GetString(await Download(body with{
                Inputs=new[]{new ReportParameterInput(emptyParameter,new("value",new[]{"13"}))}},"text/csv"));
            Assert.EndsWith("\"جمع کل\",\"\",\"0\",\"\",\"\"\r\n",empty);
            var excel=await Download(body with{Format="xlsx"},"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet");
            using(var buffer=new MemoryStream(excel))
            using(var zip=new System.IO.Compression.ZipArchive(buffer,System.IO.Compression.ZipArchiveMode.Read))
            using(var stream=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open())
            {
                System.Xml.Linq.XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
                var doc=System.Xml.Linq.XDocument.Load(stream);
                Assert.Equal(new[]{"104","1283.36","12.34"},doc.Descendants(ns+"row").Last().Elements(ns+"c").TakeLast(3)
                    .Select(c=>c.Element(ns+"v")?.Value).ToArray());
            }
            var pdf=await Download(body with{Format="pdf"},"application/pdf");
            Assert.True(pdf.AsSpan(0,5).SequenceEqual("%PDF-"u8));
        }
        finally
        {
            foreach(var flag in flags)config[flag]=original[flag];
        }
    }

    public void Dispose()=>Directory.Delete(root,true);
}
