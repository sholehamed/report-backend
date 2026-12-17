using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Report.Engine.Tests;

public class DesignerEndpointNamesTests
{
    [Fact]
    public async Task TableAndReportDesignerEndpointNamesAreGloballyDistinct()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        builder.Services.AddMediatR(cfg=>cfg.RegisterServicesFromAssembly(typeof(DesignerSourcesQuery).Assembly));
        await using var app=builder.Build();
        new global::Web.Endpoints.Table().Map(app);
        new global::Web.Endpoints.Report().Map(app);
        var names=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints)
            .Select(e=>e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName)
            .Where(n=>n!=null).ToList();
        Assert.Contains("DesignerSources",names);
        Assert.Contains("ReportDesignerSources",names);
        Assert.Contains("ReportDesignerRelatedSelection",names);
        Assert.Contains("ReportDesignerSaveRelatedSelection",names);
        foreach(var name in new[]{"CustomQueryAccess","CustomQueryList","CustomQueryAnalyze","CustomQueryCreate",
            "CustomQueryRead","CustomQuerySave","CustomQueryHistory","CustomQueryPreview","QueryDesignList","QueryDesignCreate","QueryDesignRead","QueryDesignPreview",
            "CompositionInspect","CompositionVerify","CompositionSample","ComposedCreate","ComposedList","ComposedOpen","ComposedRead","ComposedPreview",
            "ParameterProfileTargets","ParameterProfileValidate","ParameterProfileCreate","ParameterProfileList","ParameterProfileOpen","ParameterProfilePreview","ParameterProfileOptions","ParameterProfileFkSuggestions","ParameterProfileSavedOptions","ParameterProfileDependentOptions","ParameterProfileQueryOptions","ParameterProfileQuerySourceColumns","ParameterProfileQuerySourceInputs","ParameterProfileBoundQuerySourceColumns"})
            Assert.Contains(name,names);
        var independentRoutes=new Dictionary<string,string>
        {
            ["IndependentDraftCapture"]="Draft/Capture",["IndependentDraftRead"]="Draft/Read",
            ["IndependentDraftDiscard"]="Draft/Discard",["IndependentDraftValidate"]="Draft/Validate",
            ["IndependentDraftOptions"]="Draft/Options",
            ["IndependentDraftQuerySourceInputs"]="Draft/QuerySourceInputs",
            ["IndependentDraftQuerySourceColumns"]="Draft/QuerySourceColumns",
            ["IndependentDraftBoundQuerySourceColumns"]="Draft/BoundQuerySourceColumns",
            ["IndependentReportCreate"]="Create",
            ["IndependentReportList"]="List",["IndependentReportDefinition"]="Definition",
            ["IndependentReportOptions"]="Options",["IndependentReportPreview"]="Preview",["IndependentPivotPreview"]="Pivot/Preview",["IndependentAdvancedPivotPreview"]="Pivot/AdvancedPreview",["IndependentPivotSave"]="Pivot/Save",["IndependentSavedPivotPreview"]="Pivot/SavedPreview",
            ["IndependentExpressionCatalog"]="Expressions/Catalog",
            ["IndependentExpressionValidate"]="Expressions/Validate",
            ["IndependentExpressionPreview"]="Expressions/Preview",
            ["IndependentExpressionSave"]="Expressions/Save",
            ["IndependentSavedExpressionPreview"]="Expressions/SavedPreview",
            ["IndependentVisualLayoutSave"]="Layout/Visual/Save"
        };
        var routes=((IEndpointRouteBuilder)app).DataSources.SelectMany(s=>s.Endpoints).OfType<RouteEndpoint>().ToArray();
        foreach(var pair in independentRoutes)
        {
            var route=Assert.Single(routes.Where(e=>e.Metadata.GetMetadata<IEndpointNameMetadata>()?.EndpointName==pair.Key));
            Assert.EndsWith("/Designer/IndependentReports/"+pair.Value,route.RoutePattern.RawText);
            Assert.Equal(new[]{"POST"},route.Metadata.GetMetadata<IHttpMethodMetadata>()!.HttpMethods.ToArray());
        }
        Assert.Empty(names.GroupBy(n=>n,StringComparer.Ordinal).Where(g=>g.Count()>1));
    }
}
