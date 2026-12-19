using System.Text.Json;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.Extensions.DependencyInjection;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportNswagTests
{
    private static JsonElement Resolve(JsonElement document,JsonElement schema)
    {
        for(var i=0;i<8;i++)
        {
            if(schema.TryGetProperty("$ref",out var reference))
            {
                var pointer=reference.GetString()!;
                Assert.StartsWith("#/",pointer);
                schema=document;
                foreach(var part in pointer.Substring(2).Split('/'))
                    schema=schema.GetProperty(part.Replace("~1","/").Replace("~0","~"));
                continue;
            }
            if(schema.TryGetProperty("allOf",out var allOf)&&allOf.GetArrayLength()==1)
            {
                schema=allOf[0];continue;
            }
            // NSwag/NJsonSchema wraps nullable complex properties in oneOf/anyOf.
            // Resolve the unique non-null schema rather than skipping nested contract validation.
            if(schema.TryGetProperty("oneOf",out var alternatives)||schema.TryGetProperty("anyOf",out alternatives))
            {
                var nonNull=alternatives.EnumerateArray().Where(a=>
                    !a.TryGetProperty("type",out var type)||type.ValueKind!=JsonValueKind.String||type.GetString()!="null").ToArray();
                Assert.Single(nonNull);
                schema=nonNull[0];continue;
            }
            return schema;
        }
        throw new InvalidOperationException("Unexpected OpenAPI reference cycle");
    }

    private static JsonElement Schema(JsonElement document,JsonElement body)
        =>Resolve(document,body.GetProperty("content").GetProperty("application/json").GetProperty("schema"));

    private static void Properties(JsonElement schema,params string[] names)
    {
        Assert.True(schema.TryGetProperty("properties",out var properties),"Expected object properties: "+schema.GetRawText());
        var actual=properties.EnumerateObject().Select(p=>p.Name).ToArray();
        Assert.Equal(names.OrderBy(n=>n,StringComparer.Ordinal),actual.OrderBy(n=>n,StringComparer.Ordinal));
    }

    [Fact]
    public async Task GeneratedNswagDocumentExposesAllIndependentContracts()
    {
        var builder=WebApplication.CreateBuilder(new WebApplicationOptions{EnvironmentName="Production"});
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Services.AddMediatR(cfg=>cfg.RegisterServicesFromAssembly(typeof(DesignerSourcesQuery).Assembly));
        builder.Services.AddReportApiDocumentation();
        await using var app=builder.Build();
        app.UseOpenApi(s=>s.Path="/api/specification.json");
        new global::Web.Endpoints.Report().Map(app);
        await app.StartAsync();

        using var http=new HttpClient{BaseAddress=new Uri(app.Urls.Single()),Timeout=TimeSpan.FromSeconds(30)};
        using var response=await http.GetAsync("/api/specification.json");
        response.EnsureSuccessStatusCode();
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var document=json.RootElement;
        Assert.StartsWith("3.",document.GetProperty("openapi").GetString());
        var paths=document.GetProperty("paths");
        const string prefix="/Report/Report/Designer/IndependentReports/";
        var expected=new (string Route,string[] Request,string[] Success)[]
        {
            ("Draft/Capture",new[]{"manifest"},new[]{"draftGuid","expiresAt","catalogGuid","manifest","targets","metadataVerified","executionAllowed"}),
            ("Draft/Read",new[]{"draftGuid"},new[]{"draftGuid","expiresAt","catalogGuid","manifest","targets","metadataVerified","executionAllowed"}),
            ("Draft/Discard",new[]{"draftGuid"},Array.Empty<string>()),
            ("Draft/Validate",new[]{"draftGuid","document","sampleInputs"},new[]{"schemas","metadataVerified","executionAllowed"}),
            ("Draft/Options",new[]{"draftGuid","document","parameterId","inputs","page","search"},Array.Empty<string>()),
            ("Draft/QuerySourceInputs",new[]{"draftGuid","queryGuid","revisionGuid"},new[]{"queryGuid","revisionGuid","inputs","metadataVerified","executionAllowed"}),
            ("Draft/QuerySourceColumns",new[]{"draftGuid","queryGuid","revisionGuid"},new[]{"queryGuid","revisionGuid","columns","metadataVerified","executionAllowed"}),
            ("Draft/BoundQuerySourceColumns",new[]{"draftGuid","queryGuid","revisionGuid","sampleInputs"},new[]{"queryGuid","revisionGuid","columns","metadataVerified","executionAllowed"}),
            ("Create",new[]{"draftGuid","name","document","sampleInputs"},new[]{"guid","name","schemas","metadataVerified","executionAllowed"}),
            ("List",new[]{"page"},Array.Empty<string>()),
            ("Definition",new[]{"reportGuid"},new[]{"guid","name","catalogGuid","manifest","targets","parameters","metadataVerified","executionAllowed"}),
            ("Options",new[]{"reportGuid","parameterId","inputs","page","search"},Array.Empty<string>()),
            ("Preview",new[]{"reportGuid","inputs"},Array.Empty<string>()),
            ("Pivot/Preview",new[]{"reportGuid","definition","inputs"},new[]{"datasetGuid","sourceRows","columns","rows","columnTotals","grandTotal"}),
            ("Pivot/AdvancedPreview",new[]{"reportGuid","definition","inputs"},new[]{"datasetGuid","sourceRows","measures","columns","rows","columnTotals","grandTotals"}),
            ("Pivot/Save",new[]{"reportGuid","expectedRevisionGuid","pivots","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Pivot/SavedPreview",new[]{"reportGuid","expectedRevisionGuid","datasetGuid","inputs"},new[]{"reportGuid","revisionGuid","result"}),
            ("Expressions/Catalog",new[]{"reportGuid","datasetGuid","scope","inputs"},new[]{"reportGuid","datasetGuid","scope","fields","parameters","datasetAggregates","functions","maxSymbols","maxDefinitions","maxNodes","maxDepth","maxTextLength"}),
            ("Expressions/Validate",new[]{"reportGuid","program","inputs"},new[]{"reportGuid","program","symbols","requiresComplete"}),
            ("Expressions/Preview",new[]{"reportGuid","program","inputs"},new[]{"reportGuid","datasetGuid","scope","complete","rowsRead","hasMore","symbols","rows","values"}),
            ("Expressions/Save",new[]{"reportGuid","expectedRevisionGuid","expressions","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Expressions/SavedPreview",new[]{"reportGuid","expectedRevisionGuid","datasetGuid","scope","inputs"},new[]{"reportGuid","revisionGuid","result"}),
            ("Layout/Open",new[]{"reportGuid","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Layout/Save",new[]{"reportGuid","expectedRevisionGuid","document","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Layout/Visual/Save",new[]{"reportGuid","expectedRevisionGuid","visualLayout","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Layout/Preview",new[]{"reportGuid","inputs"},new[]{"reportGuid","revisionGuid","preview","tables","expressions","visualLayout","visualPivots","pivots"}),
            ("Print/Save",new[]{"reportGuid","expectedRevisionGuid","settings","inputs"},new[]{"reportGuid","revisionGuid","document"}),
            ("Print/Fonts",new[]{"reportGuid","inputs"},new[]{"fonts"}),
            ("Print/FontPreview",new[]{"reportGuid","reference","inputs"},new[]{"reference","regularFormat","regularBase64","hasBold","boldFormat","boldBase64"}),
            ("Print/PdfPreview",new[]{"reportGuid","expectedRevisionGuid","settings","inputs"},new[]{"reportGuid","revisionGuid","pdfBase64","sampleOnly"})
        };
        Assert.Equal(expected.Length,paths.EnumerateObject().Count(p=>p.Name.StartsWith(prefix,StringComparison.Ordinal)));
        foreach(var item in expected)
        {
            var operation=paths.GetProperty(prefix+item.Route).GetProperty("post");
            var body=operation.GetProperty("requestBody");
            Assert.True(body.GetProperty("required").GetBoolean());
            Properties(Schema(document,body),item.Request);
            var responses=operation.GetProperty("responses");
            var success=Schema(document,responses.GetProperty("200"));
            if(item.Success.Length>0)Properties(success,item.Success);
            else if(item.Route=="Draft/Discard")Assert.Equal("boolean",success.GetProperty("type").GetString());
            else Assert.Equal("object",success.GetProperty("type").GetString());
            if(item.Route=="Layout/Preview")
            {
                var expressions=Resolve(document,success.GetProperty("properties").GetProperty("expressions"));
                var rendered=Resolve(document,expressions.GetProperty("items"));
                Properties(rendered,"datasetGuid","scope","complete","rowsRead","hasMore","columns","rows","values");
                var columns=Resolve(document,rendered.GetProperty("properties").GetProperty("columns"));
                var column=Resolve(document,columns.GetProperty("items"));
                Properties(column,"cellGuid","label","valueType","conditionalFormat");
                var format=Resolve(document,column.GetProperty("properties").GetProperty("conditionalFormat"));
                Properties(format,"conditionCellGuid","tone","wholeRow");
                var visual=Resolve(document,success.GetProperty("properties").GetProperty("visualLayout"));
                Properties(visual,"contractVersion","blocks");
                var blocks=Resolve(document,visual.GetProperty("properties").GetProperty("blocks"));
                var block=Resolve(document,blocks.GetProperty("items"));
                Properties(block,"blockGuid","kind","datasetGuid","text","textStyle","alignment","heightMm","measureGuid","chartMode");
                foreach(var property in new[]{"visualPivots","pivots"})
                {
                    var pivots=Resolve(document,success.GetProperty("properties").GetProperty(property));
                    var pivot=Resolve(document,pivots.GetProperty("items"));
                    Properties(pivot,"definition","result");
                }
            }
            foreach(var status in new[]{"400","413","415","500"})
                Properties(Schema(document,responses.GetProperty(status)),"message");
        }
        var capture=Schema(document,paths.GetProperty(prefix+"Draft/Capture").GetProperty("post").GetProperty("requestBody"));
        var manifest=Resolve(document,capture.GetProperty("properties").GetProperty("manifest"));
        Properties(manifest,"contractVersion","datasets");
        var dataset=Resolve(document,manifest.GetProperty("properties").GetProperty("datasets").GetProperty("items"));
        Properties(dataset,"datasetGuid","label","sourceKind","designGuid");
        Assert.True(paths.TryGetProperty("/Report/Report/Designer/ParameterProfiles",out _));
        await app.StopAsync();
    }
}
