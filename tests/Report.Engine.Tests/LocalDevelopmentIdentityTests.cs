using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Application.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Builder;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.DependencyInjection;
using System.Net;
using System.Security.Claims;
using System.Text;
using System.Text.Json;
using web.Infrastructure;
using Xunit;

namespace Report.Engine.Tests;
public class LocalDevelopmentIdentityTests
{
    private static readonly Guid User=Guid.NewGuid(),Role=Guid.NewGuid(),Org=Guid.NewGuid();
    private const string Password="private-local-test-1234";
    private sealed class Env:IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Development";
        public string ApplicationName{get;set;}="LocalTests";
        public string ContentRootPath{get;set;}="";
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }
    private static IConfiguration Config(bool enabled=true)=>new ConfigurationBuilder().AddInMemoryCollection(
        new Dictionary<string,string?>{
            [LocalDevelopmentIdentity.EnabledKey]=enabled.ToString(),
            ["Report:LocalIdentity:UserGuid"]=User.ToString(),["Report:LocalIdentity:RoleGuid"]=Role.ToString(),
            ["Report:LocalIdentity:OrgLocationGuid"]=Org.ToString(),["Report:LocalIdentity:Password"]=Password,
            ["Report:EnableDemoRole"]="true",["Report:EnableDemoOrganization"]="true",
            ["Report:DemoOrganizationGuid"]=Guid.NewGuid().ToString()
        }).Build();
    private static LocalDevelopmentIdentityHost? Host(IConfiguration config,Env env)=>
        LocalDevelopmentIdentityHost.Configure(config,env,"http://127.0.0.1:1006","http://127.0.0.1:1007");
    private static readonly IServiceProvider Services=new ServiceCollection().AddOptions().BuildServiceProvider();
    private static DefaultHttpContext Request(string path,string method="GET",string? token=null,string? body=null)
    {
        var ctx=new DefaultHttpContext{RequestServices=Services};
        ctx.Connection.RemoteIpAddress=IPAddress.Loopback;ctx.Connection.LocalIpAddress=IPAddress.Loopback;
        ctx.Request.Host=new HostString("127.0.0.1",1006);ctx.Request.Headers.Origin="http://localhost:4200";
        ctx.Request.Path=path;ctx.Request.Method=method;
        if(token!=null){ctx.Request.Headers.Authorization="Bearer "+token;ctx.Request.Headers["UserRole"]="101";}
        if(body!=null){ctx.Request.Body=new MemoryStream(Encoding.UTF8.GetBytes(body));ctx.Request.ContentType="application/json";ctx.Request.ContentLength=ctx.Request.Body.Length;}
        ctx.Response.Body=new MemoryStream();
        return ctx;
    }
    private static RequestDelegate Block=>_=>throw new InvalidOperationException("Request reached Report unexpectedly.");
    private static async Task<JsonDocument> Json(DefaultHttpContext ctx){ctx.Response.Body.Position=0;return await JsonDocument.ParseAsync(ctx.Response.Body);}

    [Fact]
    public void OptInIsAbsentByDefaultAndCannotBindPublicly()
    {
        var config=Config(false);var prod=new Env{EnvironmentName="Production"};
        Assert.Null(Host(config,prod));Assert.Null(config["IssuerSigningKey"]);Assert.Null(config["Report:EnableIndependentVisualLayout"]);
        config[LocalDevelopmentIdentity.EnabledKey]="true";
        Assert.Throws<InvalidOperationException>(()=>Host(config,prod));
        Assert.Throws<InvalidOperationException>(()=>LocalDevelopmentIdentityHost.Configure(config,new Env(),"http://0.0.0.0:1006","http://127.0.0.1:1007"));
        Assert.Throws<InvalidOperationException>(()=>LocalDevelopmentIdentityHost.Configure(config,new Env(),"http://127.0.0.1:1006","http://0.0.0.0:1007"));
        config["Report:LocalIdentity:RoleGuid"]=Guid.Empty.ToString();
        Assert.Throws<InvalidOperationException>(()=>Host(config,new Env()));
    }

    [Fact]
    public void ActualHostFeaturesAreEnabledWithoutIdentityOrPermissionBypasses()
    {
        var config=Config(false);
        config["Report:EnableDemoRole"]="false";
        config["Report:EnableDemoOrganization"]="false";
        config["Report:EnableIndependentVisualLayout"]="false";
        config["ReportExport:Pdf:Enabled"]="false";
        ReportFeatures.EnableAll(config);
        foreach(var key in new[]{"Report:CatalogConnections:Enabled","Report:EnableCustomQueryPreview",
            "Report:EnableIndependentVisualLayout","Report:EnableIndependentStreaming",
            "ReportExport:Pdf:Enabled","ReportExport:Pivot:Http:Enabled",
            "ReportExport:Jobs:Worker:Enabled","ReportExport:Jobs:StreamingPdf:AssemblyEnabled",
            "ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"})
            Assert.True(config.GetValue<bool>(key),key);
        Assert.False(config.GetValue<bool>(LocalDevelopmentIdentity.EnabledKey));
        Assert.False(config.GetValue<bool>("Report:EnableDemoRole"));
        Assert.False(config.GetValue<bool>("Report:EnableDemoOrganization"));
        Assert.Empty(config.GetSection("Report:CustomQueryAuthorRoles").GetChildren());
        Assert.Empty(config.GetSection("Report:CatalogConnections:AdminRoles").GetChildren());
        Assert.Null(config["Report:CatalogConnections:EncryptionKey"]);
    }

    [Fact]
    public void CompanyHostWithoutVerifiedAdaptersDoesNotRegisterAnExportWorker()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        ReportFeatures.EnableAll(builder.Configuration);
        ReportExportHost.Configure(builder,null);
        Assert.DoesNotContain(builder.Services,x=>x.ServiceType==typeof(IIndependentExportIdentityAuthority));
        Assert.DoesNotContain(builder.Services,x=>x.ServiceType==typeof(IIndependentExportAuthenticatedCaller));
        Assert.DoesNotContain(builder.Services,x=>x.ServiceType==typeof(IndependentExportJobAdmission));
        Assert.DoesNotContain(builder.Services,x=>x.ImplementationType==typeof(IndependentExportJobHostedService));
    }

    [Fact]
    public async Task LocalExportAuthorityAndCallerNeverImpersonateAnotherOwner()
    {
        var config=Config();var env=new Env();var host=Host(config,env)!;
        var accessor=new HttpContextAccessor();
        var identity=new LocalExportIdentity(host,accessor,config,env);
        var owner=new IndependentExportOwner(User,Role,Org);
        Assert.Equal(owner,await identity.ResolveCurrent(owner,IndependentExportAccessOperation.Execute));
        Assert.Null(await identity.ResolveCurrent(owner with{Organization=Guid.NewGuid()},IndependentExportAccessOperation.Execute));
        Assert.Null(await identity.Resolve());
        var forged=Request("/Report/IndependentExportJobs");
        forged.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",User.ToString())},"fake"));
        accessor.HttpContext=forged;
        Assert.Null(await identity.Resolve());
        var login=Request("/Report/LocalIdentity/Login","POST",body:JsonSerializer.Serialize(new{username="local-admin",password=Password}));
        await host.InvokeAsync(login,Block);
        using var loginBody=await Json(login);
        var call=Request("/Report/IndependentExportJobs",token:loginBody.RootElement.GetProperty("key").GetString());
        await host.InvokeAsync(call,async ctx=>{
            accessor.HttpContext=ctx;
            Assert.Equal(owner,await identity.Resolve());
        });
        accessor.HttpContext=null;
        config["Report:LocalIdentity:RoleGuid"]=Guid.NewGuid().ToString();
        Assert.Null(await identity.ResolveCurrent(owner,IndependentExportAccessOperation.Execute));
        config["Report:LocalIdentity:RoleGuid"]=Role.ToString();
        env.EnvironmentName="Production";
        Assert.Null(await identity.ResolveCurrent(owner,IndependentExportAccessOperation.Execute));
    }

    [Fact]
    public async Task LoginSessionAndAuditUseConfiguredIdentityNotClientGuids()
    {
        var config=Config();var env=new Env();var host=Host(config,env)!;
        var login=Request("/Report/LocalIdentity/Login","POST",body:JsonSerializer.Serialize(new{username="local-admin",password=Password}));
        await host.InvokeAsync(login,Block);Assert.Equal(200,login.Response.StatusCode);
        using var loginBody=await Json(login);var token=loginBody.RootElement.GetProperty("key").GetString()!;
        Assert.StartsWith("report-local-demo:actual:",token);
        var session=Request("/Report/LocalIdentity/Session",token:token);
        await host.InvokeAsync(session,Block);
        using var sessionBody=await Json(session);Assert.Equal(Role,sessionBody.RootElement.GetProperty("roleGuid").GetGuid());
        var call=Request("/Report/Fields/FindAll",token:token);
        call.Request.Headers["OrgLocationGUID"]=Guid.NewGuid().ToString();
        call.Request.Headers["RoleGUID"]=Guid.NewGuid().ToString();
        call.Request.Headers["ClientIpAddresss"]="forged";
        await host.InvokeAsync(call,async ctx=>{
            var accessor=new HttpContextAccessor{HttpContext=ctx};
            var external=new ExternalService(accessor,env,config);
            Assert.Equal(Role,external.GetCurrentRoleGuid());Assert.Equal(Org,await external.GetCurrentOrgLocation());
            Assert.Equal(User,new AuthService(accessor).GetUserGUID());
            Assert.Equal("127.0.0.1",new AuthService(accessor).GetIpAddress());
            accessor.HttpContext=null;
        });
        var logout=Request("/Report/LocalIdentity/Logout","POST",token);
        await host.InvokeAsync(logout,Block);Assert.Equal(204,logout.Response.StatusCode);
        var revoked=Request("/Report/Fields/FindAll",token:token);
        await host.InvokeAsync(revoked,Block);Assert.Equal(401,revoked.Response.StatusCode);
    }

    [Fact]
    public async Task WrongOriginProxyRemoteAndDemoTokenNeverReachReport()
    {
        var config=Config();var env=new Env();var host=Host(config,env)!;
        var wrong=Request("/Report/LocalIdentity/Login","POST",body:JsonSerializer.Serialize(new{username="local-admin",password="demo123"}));
        await host.InvokeAsync(wrong,Block);Assert.Equal(401,wrong.Response.StatusCode);
        var forged=Request("/Report/Fields/FindAll",token:"report-local-demo:demo-admin");
        await host.InvokeAsync(forged,Block);Assert.Equal(401,forged.Response.StatusCode);
        foreach(var change in new Action<DefaultHttpContext>[]{
            ctx=>ctx.Connection.RemoteIpAddress=IPAddress.Parse("192.0.2.1"),
            ctx=>ctx.Request.Headers.Origin="http://evil.example",
            ctx=>ctx.Request.Headers["X-Forwarded-For"]="127.0.0.1",
            ctx=>ctx.Request.Host=new HostString("example.com",1006)})
        {
            var ctx=Request("/Report/Fields/FindAll");change(ctx);
            await host.InvokeAsync(ctx,Block);Assert.Equal(403,ctx.Response.StatusCode);
        }
        forged.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("OrgLocationGUID",Org.ToString())},"fake"));
        var accessor=new HttpContextAccessor{HttpContext=forged};var external=new ExternalService(accessor,env,config);
        Assert.Throws<ServiceExeption>(()=>external.GetCurrentRoleGuid());
        await Assert.ThrowsAsync<ServiceExeption>(()=>external.GetCurrentOrgLocation());
        accessor.HttpContext=null;
    }
}
