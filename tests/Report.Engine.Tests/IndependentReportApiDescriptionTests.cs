using System.Net;
using System.Text;
using System.Text.Json;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.ApiExplorer;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportApiDescriptionTests
{
    private static WebApplicationBuilder Builder()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        builder.Services.AddMediatR(cfg=>cfg.RegisterServicesFromAssembly(typeof(DesignerSourcesQuery).Assembly));
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddTransient<IApiDescriptionProvider,IndependentReportApiDescription>();
        return builder;
    }

    [Fact]
    public async Task AllIndependentRoutesDescribeRequiredJsonBodyAndTypedResponses()
    {
        var builder=Builder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app=builder.Build();
        new global::Web.Endpoints.Report().Map(app);
        await app.StartAsync();
        var expected=new (string Suffix,Type Request,Type Response)[]
        {
            ("Draft/Capture",typeof(IndependentDraftCaptureCommand),typeof(IndependentReportDraftDto)),
            ("Draft/Read",typeof(IndependentDraftReadQuery),typeof(IndependentReportDraftDto)),
            ("Draft/Discard",typeof(IndependentDraftDiscardCommand),typeof(bool)),
            ("Draft/Validate",typeof(IndependentDraftValidateCommand),typeof(IndependentReportDraftValidation)),
            ("Draft/Options",typeof(IndependentDraftOptionsQuery),typeof(ReportParameterLookupPage)),
            ("Draft/QuerySourceInputs",typeof(IndependentDraftQuerySourceInputsQuery),typeof(QueryLookupInputCatalog)),
            ("Draft/QuerySourceColumns",typeof(IndependentDraftQuerySourceColumnsQuery),typeof(CustomQueryVerifiedMetadata)),
            ("Draft/BoundQuerySourceColumns",typeof(IndependentDraftBoundQuerySourceColumnsQuery),typeof(CustomQueryVerifiedMetadata)),
            ("Create",typeof(IndependentReportCreateCommand),typeof(IndependentReportDraftSaved)),
            ("List",typeof(IndependentReportListQuery),typeof(IndependentReportDesignPage)),
            ("Definition",typeof(IndependentReportDefinitionQuery),typeof(IndependentReportSavedDefinition)),
            ("Options",typeof(IndependentReportOptionsQuery),typeof(ReportParameterLookupPage)),
            ("Preview",typeof(IndependentReportPreviewQuery),typeof(IndependentReportPreview)),
            ("Pivot/Preview",typeof(IndependentPivotPreviewQuery),typeof(ReportPivotResult)),
            ("Pivot/AdvancedPreview",typeof(IndependentAdvancedPivotPreviewQuery),typeof(ReportAdvancedPivotResult)),
            ("Pivot/Save",typeof(IndependentPivotSaveCommand),typeof(IndependentLayoutState)),
            ("Pivot/SavedPreview",typeof(IndependentSavedPivotPreviewQuery),typeof(IndependentSavedPivotPreview)),
            ("Expressions/Catalog",typeof(IndependentExpressionCatalogQuery),typeof(IndependentExpressionCatalog)),
            ("Expressions/Validate",typeof(IndependentExpressionValidateQuery),typeof(IndependentExpressionValidation)),
            ("Expressions/Preview",typeof(IndependentExpressionPreviewQuery),typeof(IndependentExpressionPreview)),
            ("Expressions/Save",typeof(IndependentExpressionSaveCommand),typeof(IndependentLayoutState)),
            ("Expressions/SavedPreview",typeof(IndependentSavedExpressionPreviewQuery),typeof(IndependentSavedExpressionPreview)),
            ("Layout/Open",typeof(IndependentLayoutOpenQuery),typeof(IndependentLayoutState)),
            ("Layout/Save",typeof(IndependentLayoutSaveCommand),typeof(IndependentLayoutState)),
            ("Layout/Visual/Save",typeof(IndependentVisualLayoutSaveCommand),typeof(IndependentLayoutState)),
            ("Layout/Preview",typeof(IndependentLayoutPreviewQuery),typeof(IndependentLayoutPreview)),
            ("Print/Save",typeof(IndependentPrintSettingsSaveCommand),typeof(IndependentLayoutState)),
            ("Print/Fonts",typeof(IndependentPrintFontListQuery),typeof(IndependentPrintFontCatalog)),
            ("Print/FontPreview",typeof(IndependentPrintFontPreviewQuery),typeof(IndependentPrintFontPreview)),
            ("Print/PdfPreview",typeof(IndependentPrintPdfPreviewQuery),typeof(IndependentPrintPdfPreviewResult))
        };
        var all=app.Services.GetRequiredService<IApiDescriptionGroupCollectionProvider>()
            .ApiDescriptionGroups.Items.SelectMany(g=>g.Items).ToArray();
        var independent=all.Where(d=>d.RelativePath?.Contains("/Designer/IndependentReports/")==true).ToArray();
        Assert.Equal(expected.Length,independent.Length);
        foreach(var item in expected)
        {
            var description=Assert.Single(independent,d=>d.RelativePath!.EndsWith("/IndependentReports/"+item.Suffix,StringComparison.Ordinal));
            Assert.Equal("POST",description.HttpMethod);
            var body=Assert.Single(description.ParameterDescriptions,p=>p.Source==BindingSource.Body);
            Assert.Equal(item.Request,body.Type);
            Assert.True(body.IsRequired);
            Assert.Contains(description.SupportedRequestFormats,f=>f.MediaType=="application/json");
            Assert.Equal(item.Response,Assert.Single(description.SupportedResponseTypes,r=>r.StatusCode==200).Type);
            foreach(var code in new[]{400,413,415,500})
                Assert.Equal(typeof(IndependentReportHttpError),Assert.Single(description.SupportedResponseTypes,r=>r.StatusCode==code).Type);
        }
        Assert.DoesNotContain(all.Where(d=>!independent.Contains(d)),d=>d.ActionDescriptor.EndpointMetadata.OfType<IndependentReportRequestMetadata>().Any());
    }

    [Fact]
    public async Task ActualHttpInvalidRequestsKeepNoStoreAndSafeErrorEnvelope()
    {
        var builder=Builder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        await using var app=builder.Build();
        new global::Web.Endpoints.Report().Map(app);
        await app.StartAsync();
        using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
        const string url="/Report/Report/Designer/IndependentReports/List";
        foreach(var item in new[]{
            (Body:"{",Type:"application/json",Status:HttpStatusCode.BadRequest),
            (Body:"{}",Type:"text/plain",Status:HttpStatusCode.UnsupportedMediaType),
            (Body:"{\"routes\":[]}",Type:"application/json",Status:HttpStatusCode.BadRequest),
            (Body:new string(' ',IndependentReportHttp.MaxBodyBytes+1),Type:"application/json",Status:HttpStatusCode.RequestEntityTooLarge)})
        {
            using var content=new StringContent(item.Body,Encoding.UTF8,item.Type);
            using var response=await http.PostAsync(url,content);
            Assert.Equal(item.Status,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore==true);
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("message",Assert.Single(json.RootElement.EnumerateObject()).Name);
            Assert.False(string.IsNullOrWhiteSpace(json.RootElement.GetProperty("message").GetString()));
        }
        // Strict expression envelopes must reject client-supplied runtime values and
        // missing CAS revisions before the application handler is resolved.
        foreach(var item in new[]{
            (Route:"Layout/Visual/Save",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"visualLayout\":null}"),
            (Route:"Layout/Visual/Save",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null}"),
            (Route:"Layout/Visual/Save",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"visualLayout\":{\"contractVersion\":1,\"blocks\":[],\"html\":\"x\"}}"),
            (Route:"Expressions/Save",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expressions\":[]}"),
            (Route:"Expressions/SavedPreview",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"datasetGuid\":\"00000000-0000-0000-0000-000000000002\",\"scope\":\"row\"}"),
            (Route:"Expressions/Preview",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"rows\":[]}"),
            (Route:"Expressions/Validate",Body:"{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"program\":{\"contractVersion\":1,\"datasetGuid\":\"00000000-0000-0000-0000-000000000002\",\"scope\":\"row\",\"bindings\":[],\"definitions\":[],\"authorizedSymbols\":[]}}")})
        {
            using var content=new StringContent(item.Body,Encoding.UTF8,"application/json");
            using var response=await http.PostAsync("/Report/Report/Designer/IndependentReports/"+item.Route,content);
            Assert.Equal(HttpStatusCode.BadRequest,response.StatusCode);
            Assert.True(response.Headers.CacheControl?.NoStore==true);
            using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("message",Assert.Single(json.RootElement.EnumerateObject()).Name);
        }
        await app.StopAsync();
    }
}
