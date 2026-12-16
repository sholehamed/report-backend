using System.Security.Claims;
using System.Text;
using Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentExportJobHttpTests
{
    private static int Code(IResult result)=>Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;
    private static DefaultHttpContext Context(IServiceProvider services,bool authenticated,string? json=null)
    {
        var context=new DefaultHttpContext{RequestServices=services};
        if(authenticated)
            context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",Guid.NewGuid().ToString())},"fixture"));
        if(json!=null)
        {
            var bytes=Encoding.UTF8.GetBytes(json);
            context.Request.Body=new MemoryStream(bytes);
            context.Request.ContentLength=bytes.Length;
            context.Request.ContentType="application/json";
        }
        return context;
    }

    [Fact]
    public async Task MappingIsExplicitAndNamesAndMethodsAreStable()
    {
        var builder=WebApplication.CreateBuilder();
        await using var app=builder.Build();
        Assert.False(typeof(web.Infrastructure.EndpointGroupBase).IsAssignableFrom(typeof(IndependentExportJobHttp)));
        app.MapIndependentExportJobs();
        var routes=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().ToArray();
        var expected=new Dictionary<string,(string Path,string Method)>
        {
            ["IndependentExportJobEnqueue"]=("/Report/IndependentExportJobs/","POST"),
            ["IndependentExportJobHistory"]=("/Report/IndependentExportJobs/History","GET"),
            ["IndependentExportJobStatus"]=("/Report/IndependentExportJobs/{id:guid}","GET"),
            ["IndependentExportJobCancel"]=("/Report/IndependentExportJobs/{id:guid}/Cancel","POST"),
            ["IndependentExportJobDownload"]=("/Report/IndependentExportJobs/{id:guid}/Download","GET")
        };
        Assert.Equal(expected.Count,routes.Length);
        foreach(var pair in expected)
        {
            var route=Assert.Single(routes.Where(r=>r.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName==pair.Key));
            Assert.Equal(pair.Value.Path.TrimEnd('/'),route.RoutePattern.RawText!.TrimEnd('/'));
            Assert.Equal(pair.Value.Method,Assert.Single(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
        }
    }

    [Fact]
    public async Task DisabledAndUnauthenticatedRequestsNeverResolveBusinessServices()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        var id=Guid.NewGuid();
        var context=Context(services,false);
        Assert.Equal(404,Code(await IndependentExportJobHttp.Status(context,id,default)));
        Assert.Equal(404,Code(await IndependentExportJobHttp.History(context,default)));
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
        config["ReportExport:Jobs:Enabled"]="true";
        config["ReportExport:Jobs:Management:Enabled"]="true";
        config["ReportExport:Jobs:Http:Enabled"]="true";
        Assert.Equal(404,Code(await IndependentExportJobHttp.Enqueue(context,default)));
        config["ReportExport:Jobs:Admission:Enabled"]="true";
        Assert.Equal(401,Code(await IndependentExportJobHttp.Enqueue(context,default)));
        Assert.Equal(401,Code(await IndependentExportJobHttp.Cancel(context,id,default)));
        Assert.Equal(401,Code(await IndependentExportJobHttp.Download(context,id,default)));
        Assert.Equal(401,Code(await IndependentExportJobHttp.History(context,default)));
        context=Context(services,true);
        Assert.Equal(503,Code(await IndependentExportJobHttp.Status(context,id,default)));
        Assert.Equal(503,Code(await IndependentExportJobHttp.History(context,default)));
        Assert.Equal(503,Code(await IndependentExportJobHttp.Enqueue(context,default)));
    }

    [Fact]
    public async Task StrictJsonRejectsInjectedIdentityStampAndOversizedBodyBeforeAdmission()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ReportExport:Jobs:Enabled"]="true",["ReportExport:Jobs:Management:Enabled"]="true",
            ["ReportExport:Jobs:Http:Enabled"]="true",["ReportExport:Jobs:Admission:Enabled"]="true"
        }).Build();
        // Unusable service dependencies are intentional: malformed input must
        // be rejected by the transport before the service is ever invoked.
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config)
            .AddSingleton(new IndependentExportJobAdmission(null!,null!,null!,config))
            .AddSingleton(new IndependentExportJobManagement(null!,null!,null!,null!,config,TimeProvider.System))
            .BuildServiceProvider();
        foreach(var body in new[]{"{\"owner\":{}}","{\"definitionStamp\":\"fake\"}","null","{"})
            Assert.Equal(400,Code(await IndependentExportJobHttp.Enqueue(Context(services,true,body),default)));
        Assert.Equal(400,Code(await IndependentExportJobHttp.Cancel(Context(services,true,"{\"revision\":1,\"owner\":{}}"),Guid.NewGuid(),default)));
        var oversized=Context(services,true,"{}");
        oversized.Request.ContentLength=IndependentReportHttp.MaxBodyBytes+1;
        Assert.Equal(413,Code(await IndependentExportJobHttp.Enqueue(oversized,default)));
        var nonJson=Context(services,true,"{}");
        nonJson.Request.ContentType="text/plain";
        Assert.Equal(415,Code(await IndependentExportJobHttp.Enqueue(nonJson,default)));
    }
}
