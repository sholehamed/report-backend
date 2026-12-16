using System.IdentityModel.Tokens.Jwt;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Claims;
using System.Security.Cryptography;
using Application.Core.Report_core.Queries;
using Dapper;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.IdentityModel.Tokens;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentExportJobNetworkTests
{
    // Fixture-only authenticated caller; production company membership adapter
    // remains mandatory. Never read a caller identity from client body/headers.
    private sealed class Caller(IHttpContextAccessor accessor):IIndependentExportAuthenticatedCaller
    {
        public Task<IndependentExportOwner?> Resolve(CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            var principal=accessor.HttpContext?.User;
            if(principal?.Identity?.IsAuthenticated!=true)return Task.FromResult<IndependentExportOwner?>(null);
            Guid Read(string name)=>Guid.Parse(principal.FindFirst(name)!.Value);
            return Task.FromResult<IndependentExportOwner?>(new(Read("fixture_user"),Read("fixture_role"),Read("fixture_org")));
        }
    }

    private sealed class Pinning:IIndependentExportJobPinning
    {
        public Task<IndependentExportJobRequest> Pin(IndependentExportOwner owner,Guid report,Guid? expectedRevision,
            string format,Guid key,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult(IndependentExportJobRequest.Freeze(owner,report,expectedRevision,new string('a',64),format,key,supplied));
        }
    }

    private sealed class AccessPolicy
    {
        public System.Collections.Concurrent.ConcurrentDictionary<Guid,bool> DeniedKeys {get;}=new();
    }

    private sealed class Scope(AccessPolicy policy):IIndependentExportJobScope,IIndependentExportAccess,IIndependentExportRenderer
    {
        public IIndependentExportAccess Access=>this;
        public IIndependentExportRenderer Renderer=>this;
        public ValueTask DisposeAsync()=>ValueTask.CompletedTask;
        public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(policy.DeniedKeys.ContainsKey(request.IdempotencyKey))
                throw new Application.Common.Exceptions.ServiceExeption("fixture denied");
            return Task.CompletedTask;
        }
        public Task<Stream> Render(IndependentExportJobRequest request,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<Stream>(new MemoryStream(new byte[]{1,2,3,4}));
        }
    }

    private sealed class Factory(AccessPolicy policy):IIndependentExportJobScopeFactory
    {
        public Task<IIndependentExportJobScope> Open(IndependentExportJobRequest request,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            return Task.FromResult<IIndependentExportJobScope>(new Scope(policy));
        }
    }

    [Fact]
    public async Task AuthenticatedHttpAdmissionCancellationAndDownloadUseDurableOwnerScopedState()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var database="RptExportHttp_"+Guid.NewGuid().ToString("N");
        var db=new SqlConnectionStringBuilder(cs){InitialCatalog="master"};
        await using var admin=new SqlConnection(db.ConnectionString);
        await admin.OpenAsync();
        await admin.ExecuteAsync($"CREATE DATABASE [{database}]");
        var root=Directory.CreateTempSubdirectory("report-export-http-").FullName;
        try
        {
            db.InitialCatalog=database;
            await using(var con=new SqlConnection(db.ConnectionString))
            {
                await con.OpenAsync();
                await con.ExecuteAsync("CREATE TABLE dbo.IndependentReportDesign(GUID uniqueidentifier NOT NULL PRIMARY KEY); CREATE TABLE dbo.IndependentReportLayout(GUID uniqueidentifier NOT NULL PRIMARY KEY);");
                await con.ExecuteAsync(await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-36E6b-export-job.sql")));
            }
            var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(db.ConnectionString).Options;
            var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName=Environments.Production});
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            foreach(var flag in new[]{"Enabled","Management:Enabled","Http:Enabled","Admission:Enabled","Storage:Enabled","Renderer:Enabled"})
                builder.Configuration["ReportExport:Jobs:"+flag]="true";
            builder.Configuration["ReportExport:Jobs:Storage:Root"]=root;
            builder.Configuration["ReportExport:Jobs:Worker:Enabled"]="false";
            builder.Configuration["ReportExport:Jobs:Worker:PollSeconds"]="1";
            builder.Configuration["ReportExport:Jobs:Maintenance:Enabled"]="false";
            var signingKey=new SymmetricSecurityKey(RandomNumberGenerator.GetBytes(32));
            const string issuer="export-http-fixture",audience="export-http-fixture-client";
            builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer(o=>
            {
                o.MapInboundClaims=false;
                o.TokenValidationParameters=new TokenValidationParameters
                {
                    ValidIssuer=issuer,ValidAudience=audience,IssuerSigningKey=signingKey,
                    ValidateIssuer=true,ValidateAudience=true,ValidateIssuerSigningKey=true,
                    ValidateLifetime=true,RequireExpirationTime=true,RequireSignedTokens=true,ClockSkew=TimeSpan.Zero
                };
            });
            builder.Services.AddAuthorization();
            builder.Services.AddHttpContextAccessor();
            builder.Services.AddIndependentExportJobRuntime(options);
            builder.Services.AddScoped<IIndependentExportAuthenticatedCaller>(sp=>new Caller(sp.GetRequiredService<IHttpContextAccessor>()));
            builder.Services.AddScoped<IIndependentExportJobPinning>(_=>new Pinning());
            var accessPolicy=new AccessPolicy();
            builder.Services.AddScoped<IIndependentExportJobScopeFactory>(_=>new Factory(accessPolicy));
            builder.Services.AddIndependentExportJobHostedProcessing();
            await using var app=builder.Build();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapIndependentExportJobs();
            var owner=new IndependentExportOwner(Guid.NewGuid(),Guid.NewGuid(),Guid.NewGuid());
            string Token(IndependentExportOwner identity,bool expired=false)
            {
                var now=DateTime.UtcNow;
                return new JwtSecurityTokenHandler().WriteToken(new JwtSecurityToken(issuer,audience,
                    new[]{new Claim("fixture_user",identity.User.ToString()),new Claim("fixture_role",identity.Role.ToString()),
                        new Claim("fixture_org",identity.Organization.ToString())},
                    now.AddMinutes(-10),expired?now.AddMinutes(-1):now.AddMinutes(10),
                    new SigningCredentials(signingKey,SecurityAlgorithms.HmacSha256)));
            }
            using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(60));
            var ct=timeout.Token;
            const string route="/Report/IndependentExportJobs";
            await app.StartAsync(ct);
            try
            {
                using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(20)};
                void Authenticate(IndependentExportOwner identity,bool expired=false)
                    =>http.DefaultRequestHeaders.Authorization=new AuthenticationHeaderValue("Bearer",Token(identity,expired));
                var body=new IndependentExportEnqueueBody(Guid.NewGuid(),Guid.NewGuid(),"pdf",Guid.NewGuid(),null);
                async Task<IndependentExportJobView> Admit(IndependentExportEnqueueBody input)
                {
                    using var response=await http.PostAsJsonAsync(route+"/",input,ct);
                    response.EnsureSuccessStatusCode();
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    return (await response.Content.ReadFromJsonAsync<IndependentExportJobView>(cancellationToken:ct))!;
                }
                async Task Expect(HttpResponseMessage response,HttpStatusCode expected)
                {
                    using(response)
                    {
                        Assert.Equal(expected,response.StatusCode);
                        Assert.True(response.Headers.CacheControl?.NoStore);
                        _=await response.Content.ReadAsStringAsync(ct);
                    }
                }
                await Expect(await http.PostAsJsonAsync(route+"/",body,ct),HttpStatusCode.Unauthorized);
                Authenticate(owner,true);
                await Expect(await http.PostAsJsonAsync(route+"/",body,ct),HttpStatusCode.Unauthorized);
                Authenticate(owner);
                var queued=await Admit(body);
                Assert.Equal("Queued",queued.Status);
                Assert.False(queued.CanDownload);
                Assert.Equal(queued.Id,(await Admit(body)).Id);
                await Expect(await http.PostAsJsonAsync(route+"/",body with{Format="xlsx"},ct),HttpStatusCode.BadRequest);
                await Expect(await http.GetAsync($"{route}/{queued.Id}/Download",ct),HttpStatusCode.NotFound);
                foreach(var other in new[]{owner with{User=Guid.NewGuid()},owner with{Role=Guid.NewGuid()},owner with{Organization=Guid.NewGuid()}})
                {
                    Authenticate(other);
                    await Expect(await http.GetAsync($"{route}/{queued.Id}",ct),HttpStatusCode.NotFound);
                    await Expect(await http.GetAsync($"{route}/{queued.Id}/Download",ct),HttpStatusCode.NotFound);
                    await Expect(await http.PostAsJsonAsync($"{route}/{queued.Id}/Cancel",new IndependentExportCancelBody(queued.Revision),ct),HttpStatusCode.BadRequest);
                }
                Authenticate(owner);
                await Expect(await http.PostAsJsonAsync($"{route}/{queued.Id}/Cancel",new IndependentExportCancelBody(queued.Revision+1),ct),HttpStatusCode.BadRequest);
                using(var cancel=await http.PostAsJsonAsync($"{route}/{queued.Id}/Cancel",new IndependentExportCancelBody(queued.Revision),ct))
                {
                    cancel.EnsureSuccessStatusCode();
                    Assert.Equal("Cancelled",(await cancel.Content.ReadFromJsonAsync<IndependentExportJobView>(cancellationToken:ct))!.Status);
                }
                var next=await Admit(body with{IdempotencyKey=Guid.NewGuid()});
                builder.Configuration["ReportExport:Jobs:Worker:Enabled"]="true";
                IndependentExportJobView status;
                do
                {
                    status=(await http.GetFromJsonAsync<IndependentExportJobView>($"{route}/{next.Id}",ct))!;
                    if(status.Status!="Succeeded")await Task.Delay(100,ct);
                }while(status.Status!="Succeeded");
                Assert.True(status.CanDownload);
                using(var response=await http.GetAsync($"{route}/{next.Id}/Download",ct))
                {
                    response.EnsureSuccessStatusCode();
                    Assert.Equal("application/pdf",response.Content.Headers.ContentType!.MediaType);
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    Assert.Contains("report-"+next.Id.ToString("N")+".pdf",response.Content.Headers.ContentDisposition!.ToString());
                    Assert.Equal(new byte[]{1,2,3,4},await response.Content.ReadAsByteArrayAsync(ct));
                }
                Authenticate(owner with{Organization=Guid.NewGuid()});
                await Expect(await http.GetAsync($"{route}/{next.Id}/Download",ct),HttpStatusCode.NotFound);
                Authenticate(owner,true);
                await Expect(await http.GetAsync($"{route}/{next.Id}/Download",ct),HttpStatusCode.Unauthorized);
                Authenticate(owner);
                // History is reloaded from SQL, not from client session state.
                builder.Configuration["ReportExport:Jobs:Worker:Enabled"]="false";
                var expectedIds=new HashSet<Guid>{queued.Id,next.Id};
                var hiddenKey=Guid.NewGuid();
                Guid hiddenId=Guid.Empty;
                for(var i=0;i<10;i++)
                {
                    var extra=await Admit(body with{IdempotencyKey=i==0?hiddenKey:Guid.NewGuid()});
                    if(i==0)hiddenId=extra.Id;else expectedIds.Add(extra.Id);
                }
                accessPolicy.DeniedKeys.TryAdd(hiddenKey,true);
                var otherReport=await Admit(body with{ReportGuid=Guid.NewGuid(),IdempotencyKey=Guid.NewGuid()});
                string HistoryUrl(int page)=>$"{route}/History?reportGuid={body.ReportGuid:D}&page={page}";
                var seen=new HashSet<Guid>();
                for(var page=1;page<=2;page++)
                {
                    using var response=await http.GetAsync(HistoryUrl(page),ct);
                    response.EnsureSuccessStatusCode();
                    Assert.True(response.Headers.CacheControl?.NoStore);
                    var history=(await response.Content.ReadFromJsonAsync<IndependentExportJobHistory>(cancellationToken:ct))!;
                    Assert.Equal(page,history.Page);
                    Assert.Equal(page==1,history.HasMore);
                    Assert.InRange(history.Items.Count,1,10);
                    foreach(var item in history.Items)
                    {
                        Assert.True(seen.Add(item.Id));
                        Assert.DoesNotContain(item.Id,new[]{hiddenId,otherReport.Id});
                    }
                }
                Assert.True(expectedIds.SetEquals(seen));
                await Expect(await http.GetAsync($"{route}/{hiddenId}",ct),HttpStatusCode.NotFound);
                await Expect(await http.GetAsync(HistoryUrl(0),ct),HttpStatusCode.BadRequest);
                await Expect(await http.GetAsync(HistoryUrl(101),ct),HttpStatusCode.BadRequest);
                await Expect(await http.GetAsync(HistoryUrl(1)+"&owner="+owner.User,ct),HttpStatusCode.BadRequest);
                foreach(var other in new[]{owner with{User=Guid.NewGuid()},owner with{Role=Guid.NewGuid()},owner with{Organization=Guid.NewGuid()}})
                {
                    Authenticate(other);
                    var history=await http.GetFromJsonAsync<IndependentExportJobHistory>(HistoryUrl(1),ct);
                    Assert.Empty(history!.Items);
                    Assert.False(history.HasMore);
                }
                Authenticate(owner,true);
                await Expect(await http.GetAsync(HistoryUrl(1),ct),HttpStatusCode.Unauthorized);
                Authenticate(owner);
                builder.Configuration["ReportExport:Jobs:Http:Enabled"]="false";
                await Expect(await http.GetAsync(HistoryUrl(1),ct),HttpStatusCode.NotFound);
                await Expect(await http.GetAsync($"{route}/{next.Id}",ct),HttpStatusCode.NotFound);
            }
            finally
            {
                using var stop=new CancellationTokenSource(TimeSpan.FromSeconds(15));
                await app.StopAsync(stop.Token);
            }
        }
        finally
        {
            Directory.Delete(root,true);
            SqlConnection.ClearAllPools();
            await admin.ExecuteAsync($"ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]");
        }
    }
}
