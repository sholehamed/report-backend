using System.Security.Claims;
using System.Text;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentQueryExportHttpTests
{
    private static int Code(IResult result)=>Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;
    [Fact]
    public async Task DirectDownloadIsPostOnlyAndMappedExplicitly()
    {
        var builder=WebApplication.CreateBuilder();
        await using var app=builder.Build();
        app.MapIndependentQueryExports();
        var route=Assert.Single(((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>());
        Assert.Equal("/Report/IndependentQueryExports/Download",route.RoutePattern.RawText);
        Assert.Equal("IndependentQueryExportDownload",route.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName);
        Assert.Equal("POST",Assert.Single(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
        Assert.Equal(typeof(IndependentQueryExportBody),route.Metadata.GetMetadata<IndependentReportRequestMetadata>()!.RequestType);
    }
    [Fact]
    public async Task AnonymousOrHeaderOnlyCallerCannotDownloadAndRevisionIsRequired()
    {
        using var services=new ServiceCollection().BuildServiceProvider();
        var context=new DefaultHttpContext{RequestServices=services};
        context.Request.Headers["UserRole"]="101";
        Assert.Equal(401,Code(await IndependentQueryExportHttp.Download(context,default)));
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
        context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",Guid.NewGuid().ToString())},"fixture"));
        context.Request.ContentType="application/json";
        foreach(var json in new[]{
            "{\"reportGuid\":\""+Guid.NewGuid()+"\",\"format\":\"pdf\",\"inputs\":[]}",
            "{\"reportGuid\":\""+Guid.NewGuid()+"\",\"expectedRevisionGuid\":null,\"format\":\"pdf\",\"role\":\"fake\"}"})
        {
            using var body=new MemoryStream(Encoding.UTF8.GetBytes(json));
            context.Request.Body=body;
            context.Request.ContentLength=body.Length;
            Assert.Equal(400,Code(await IndependentQueryExportHttp.Download(context,default)));
        }
    }
    [Fact]
    public async Task DirectRendererRequiresAuthenticatedPrincipalAndUniqueUserBeforeAccessingReport()
    {
        var configuration=new ConfigurationBuilder().AddInMemoryCollection().Build();
        var context=new DefaultHttpContext();
        var accessor=new HttpContextAccessor{HttpContext=context};
        var export=new IndependentRequestExport(null!,null!,null!,null!,null!,null!,accessor,configuration);
        try
        {
            await Assert.ThrowsAsync<Application.Common.Exceptions.ServiceExeption>(()=>
                export.Download(Guid.NewGuid(),null,"xlsx",Array.Empty<ReportParameterInput>()));
            await Assert.ThrowsAsync<Application.Common.Exceptions.ServiceExeption>(()=>
                export.Page(Guid.NewGuid(),null,Array.Empty<ReportParameterInput>(),1,50));
            await Assert.ThrowsAsync<Application.Common.Exceptions.ServiceExeption>(()=>
                export.Page(Guid.NewGuid(),null,Array.Empty<ReportParameterInput>(),0,50));
            await Assert.ThrowsAsync<Application.Common.Exceptions.ServiceExeption>(()=>
                export.PdfData(Guid.NewGuid(),null,Array.Empty<ReportParameterInput>()));
            context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{
                new Claim("Id",Guid.NewGuid().ToString()),new Claim("Id",Guid.NewGuid().ToString())},"fixture"));
            await Assert.ThrowsAsync<Application.Common.Exceptions.ServiceExeption>(()=>
                export.Download(Guid.NewGuid(),null,"pdf",Array.Empty<ReportParameterInput>()));
        }
        finally{accessor.HttpContext=null;}
    }
}
