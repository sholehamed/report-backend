using System.Security.Claims;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentPivotExportHttpTests
{
    private static int Code(IResult result)=>Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode!.Value;

    [Fact]
    public async Task MappingIsExplicitAndDownloadIsPostOnly()
    {
        var builder=WebApplication.CreateBuilder();
        await using var app=builder.Build();
        Assert.False(typeof(web.Infrastructure.EndpointGroupBase).IsAssignableFrom(typeof(IndependentPivotExportHttp)));
        var endpoints=(IEndpointRouteBuilder)app;
        Assert.Empty(endpoints.DataSources.SelectMany(s=>s.Endpoints));
        app.MapIndependentPivotExports();
        var route=Assert.Single(endpoints.DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>());
        Assert.Equal("/Report/IndependentPivotExports/Download",route.RoutePattern.RawText);
        Assert.Equal("IndependentPivotExportDownload",route.Metadata.GetMetadata<IEndpointNameMetadata>()!.EndpointName);
        Assert.Equal("POST",Assert.Single(route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods));
    }

    [Fact]
    public async Task DisabledUnauthenticatedAndMissingAdaptersFailClosed()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        using var services=new ServiceCollection().AddSingleton<IConfiguration>(config).BuildServiceProvider();
        var context=new DefaultHttpContext{RequestServices=services};
        context.Request.Headers["UserRole"]="101";
        Assert.Equal(404,Code(await IndependentPivotExportHttp.Download(context,default)));
        foreach(var flag in new[]{"ReportExport:Pivot:Enabled","ReportExport:Pivot:Http:Enabled",
            "Report:EnableIndependentLayoutExport","Report:EnableIndependentTableLayouts",
            "Report:EnableIndependentPivotPreview","Report:EnableTableFooterDatasetTotals"})
            config[flag]="true";
        Assert.Equal(401,Code(await IndependentPivotExportHttp.Download(context,default)));
        context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",Guid.NewGuid().ToString())},"fixture"));
        Assert.Equal(503,Code(await IndependentPivotExportHttp.Download(context,default)));
        config["ReportExport:Pivot:Http:Enabled"]="false";
        Assert.Equal(404,Code(await IndependentPivotExportHttp.Download(context,default)));
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public void BrowserFixtureGateRequiresAllPrerequisitesAndClosesExplicitly()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        var prerequisites=new[]{"Report:EnableIndependentLayoutExport","Report:EnableIndependentTableLayouts",
            "Report:EnableIndependentPivotPreview","Report:EnableTableFooterDatasetTotals","ReportExport:Pdf:Enabled"};
        foreach(var flag in prerequisites)config[flag]="true";
        foreach(var flag in prerequisites)
        {
            config[flag]="false";
            Assert.Throws<InvalidOperationException>(()=>IndependentExportBrowserFixture.SetPivotDownloadGate(config,true));
            Assert.False(config.GetValue<bool>("ReportExport:Pivot:Enabled"));
            Assert.False(config.GetValue<bool>("ReportExport:Pivot:Http:Enabled"));
            config[flag]="true";
        }
        IndependentExportBrowserFixture.SetPivotDownloadGate(config,true);
        Assert.True(config.GetValue<bool>("ReportExport:Pivot:Enabled"));
        Assert.True(config.GetValue<bool>("ReportExport:Pivot:Http:Enabled"));
        IndependentExportBrowserFixture.SetPivotDownloadGate(config,false);
        Assert.False(config.GetValue<bool>("ReportExport:Pivot:Enabled"));
        Assert.False(config.GetValue<bool>("ReportExport:Pivot:Http:Enabled"));
        foreach(var flag in prerequisites)Assert.True(config.GetValue<bool>(flag));
    }
}
