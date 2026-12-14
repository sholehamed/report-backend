using Application.Repository;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using NSwag;
using NSwag.Generation.Processors;
using NSwag.Generation.Processors.Security;
using System.Net;
using web.Services;

namespace Microsoft.Extensions.DependencyInjection;

public static class DependencyInjection
{
    public static void AddWebServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddDatabaseDeveloperPageExceptionFilter();


        builder.Services.AddHttpContextAccessor();


        builder.Services.AddExceptionHandler<CustomExceptionHandler>();


        // Customise default API behaviour
        builder.Services.Configure<ApiBehaviorOptions>(options =>
            options.SuppressModelStateInvalidFilter = true);

        builder.Services.AddReportApiDocumentation();

        string Report_URL = Environment.GetEnvironmentVariable("Report_URL").ToLower().Replace("http://","").Replace("https://","");
        string Report_GRPCUrl = Environment.GetEnvironmentVariable("Report_GRPCUrl").ToLower().Replace("http://","").Replace("https://","");

        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Parse(Report_URL.Split(":")[0]), int.Parse(Report_URL.Split(":")[1]), listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http1;
            });
        });
        builder.WebHost.ConfigureKestrel(options =>
        {
            options.Listen(IPAddress.Parse(Report_GRPCUrl.Split(":")[0]), int.Parse(Report_GRPCUrl.Split(":")[1]), listenOptions =>
            {
                listenOptions.Protocols = HttpProtocols.Http2;
            });
        });
        
        builder.Services.AddGrpc();
        
        //builder.Services.AddBolutGRPC();
        builder.Services.AddTransient<ExternalService, ExternalService>();
    }

    // Shared by the production host and the generated-document integration fixture.
    public static IServiceCollection AddReportApiDocumentation(this IServiceCollection services)
    {
        services.AddEndpointsApiExplorer();
        services.AddTransient<Microsoft.AspNetCore.Mvc.ApiExplorer.IApiDescriptionProvider, Web.Endpoints.IndependentReportApiDescription>();

        services.AddOpenApiDocument((configure, sp) =>
        {
            configure.Title = "CleanArchitecture API";

            configure.AddSecurity("JWT", Enumerable.Empty<string>(), new OpenApiSecurityScheme
            {
                Type = OpenApiSecuritySchemeType.ApiKey,
                Name = "Authorization",
                In = OpenApiSecurityApiKeyLocation.Header,
                Description = "Type into the textbox: Bearer {your JWT token}."
            });

            configure.SchemaSettings.SchemaProcessors.Add(new CustomSchemaProcessor());

            configure.OperationProcessors.Add(new AspNetCoreOperationSecurityScopeProcessor("JWT"));
            configure.OperationProcessors.Add(new OperationSummaryAndDescriptionProcessor());
        });
        return services;
    }
}