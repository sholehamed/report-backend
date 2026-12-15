using System.Security.Claims;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontHttpTests
{
    private static IConfiguration Config(bool enabled=true,bool isolated=true)
        =>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Fonts:EnableManagementHttp"]=enabled.ToString(),
            ["ReportExport:Fonts:EnableCustomAuthoring"]="true",
            ["ReportExport:Fonts:Sanitizer:Enabled"]="true",
            ["ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"]=isolated.ToString(),
            ["ReportExport:Fonts:Sanitizer:IsolationLauncherPath"]="/test/launcher",
            ["ReportExport:Fonts:Sanitizer:MaxInputBytes"]="1024"
        }).Build();

    private static DefaultHttpContext Context(bool authenticated)
    {
        var ctx=new DefaultHttpContext();
        if(authenticated)
            ctx.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim(ClaimTypes.NameIdentifier,"fixture")},"fixture"));
        return ctx;
    }

    private static void Check(HttpContext context,IResult result,int code)
    {
        Assert.Equal(code,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
    }

    [Theory]
    [InlineData(false,true,404)]
    [InlineData(true,false,401)]
    public async Task DisabledOrAnonymousRequestsNeverInvokeAuthorizationOrWork(bool enabled,bool authenticated,int status)
    {
        var ctx=Context(authenticated);
        var calls=0;
        var result=await CustomPrintFontHttp.Run<int>(ctx,Config(enabled),ct=>{calls++;return Task.CompletedTask;},
            ct=>{calls++;return Task.FromResult(1);},default);
        Check(ctx,result,status);
        Assert.Equal(0,calls);
    }

    [Fact]
    public async Task DeniedScopeNeverInvokesUploadOrExposesExceptionDetails()
    {
        var ctx=Context(true);
        var called=false;
        var result=await CustomPrintFontHttp.Run<int>(ctx,Config(),
            ct=>Task.FromException(new ServiceExeption("fixture-private-detail")),
            ct=>{called=true;return Task.FromResult(1);},default);
        Check(ctx,result,403);
        Assert.False(called);
        Assert.DoesNotContain("fixture-private-detail",
            System.Text.Json.JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value));
    }

    [Theory]
    [InlineData(false,100,"multipart/form-data; boundary=fixture",400)]
    [InlineData(true,null,"multipart/form-data; boundary=fixture",411)]
    [InlineData(true,66049,"multipart/form-data; boundary=fixture",413)]
    [InlineData(true,100,"application/json",415)]
    public async Task UploadTransportRejectsMissingIsolationLengthOrMediaType(bool isolated,int? length,string mediaType,int code)
    {
        var ctx=Context(true);
        ctx.Request.ContentLength=length;
        ctx.Request.ContentType=mediaType;
        // These cases must fail before invoking management or reading the request.
        var config=Config(isolated:isolated);
        var result=await CustomPrintFontHttp.Run(ctx,config,ct=>Task.CompletedTask,
            ct=>CustomPrintFontHttp.Upload(ctx,config,null!,null,ct),default);
        Check(ctx,result,code);
    }

    [Fact]
    public async Task FontManagementRoutesHaveDistinctNamesAndMethods()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        await using var app=builder.Build();
        new CustomPrintFonts().Map(app);
        var routes=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().ToArray();
        Assert.Equal(3,routes.Length);
        var list=Assert.Single(routes.Where(r=>r.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName=="CustomPrintFontList"));
        Assert.EndsWith("/Report/CustomPrintFonts/List",list.RoutePattern.RawText);
        Assert.Equal(new[]{"GET"},list.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods);
        Assert.All(routes.Where(r=>r!=list),r=>Assert.Equal(new[]{"POST"},r.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
    }
}
