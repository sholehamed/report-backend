using System.Data;
using Application.Common.Interfaces;
using Infrastructure.Data;
using Infrastructure.Data.Interceptors;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Hosting;
using Infrastructure;

namespace Microsoft.Extensions.DependencyInjection;

public static class DependencyInjection
{
    public static void AddInfrastructureServices(this IHostApplicationBuilder builder)
    {
        builder.Services.AddCors(options =>
        {
            options.AddPolicy("AllowAll", builder =>
            {
                builder.AllowAnyOrigin()
                    .AllowAnyHeader()
                    .AllowAnyMethod();
            });
        });

        var DBNAME = "ASD_Report";
        //var DBNAME = "ReportGenerator";
        var DbType = Environment.GetEnvironmentVariable("DbType") ?? "1";

        var UseNpgsqlConnectionString =
            $"Server={Environment.GetEnvironmentVariable("DataBaseServer")};Port={Environment.GetEnvironmentVariable("DataBasePort")};Database={DBNAME};Username={Environment.GetEnvironmentVariable("DataBaseUsername")};Password={Environment.GetEnvironmentVariable("DataBasePassword")};";
        // PostgreSQL metadata remains independent of the legacy SQL Server
        // access path. SQL credentials must come from host secret configuration.
        string SqlConnectionString() => ReportHostConfiguration.RequireSqlServerConnectionString(builder.Configuration);

        builder.Services.AddScoped<ISaveChangesInterceptor, AuditableEntityInterceptor>();
        builder.Services.AddScoped<ISaveChangesInterceptor, DispatchDomainEventsInterceptor>();

        builder.Services.AddDbContext<ApplicationDbContext>((sp, options) =>
        {
            options.AddInterceptors(sp.GetServices<ISaveChangesInterceptor>());
            switch (DbType)
            {
                case "1":
                {
                    options.UseNpgsql(UseNpgsqlConnectionString);
                    AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior", true);
                    break;
                }
                case "2":
                {
                    options.UseSqlServer(SqlConnectionString());
                    break;
                }
            }
        });
        
        builder.Services.AddTransient<IDbConnection>(sp =>
            new SqlConnection(SqlConnectionString()));


        builder.Services.AddScoped<CatalogQueryConnectionResolver>();
        builder.Services.AddScoped<Application.Core.SqlDatabase_core.ICatalogConnectionAdministration,CatalogConnectionAdministration>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ICustomQueryMetadataVerifier,CustomQueryMetadataVerifier>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.CustomQueryMetadataService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ICustomQueryCompositionVerifier,CustomQueryMetadataVerifier>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.CustomQueryCompositionService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ComposedReportDesignService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.QueryReportDesignService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportParameterProfileService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentDatasetSourceResolver>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentDatasetPreflight>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportDesignStore>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportLayoutStore>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportLayoutRuntime>();
        builder.Services.AddSingleton<Application.Core.Report_core.Queries.IIndependentReportPdfRenderer,Infrastructure.Services.ChromiumReportPdfRenderer>();
        builder.Services.AddSingleton<Application.Core.Report_core.Queries.IIndependentPrintFontRegistry,Infrastructure.Services.BundledPrintFontRegistry>();
        builder.Services.AddSingleton<Application.Core.Report_core.Queries.IPrintFontSanitizer,Infrastructure.Services.OtsPrintFontSanitizer>();
        builder.Services.AddSingleton<Application.Core.Report_core.Queries.ICustomPrintFontStorage,Infrastructure.Services.PrivateCustomPrintFontStorage>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.CustomPrintFontService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.CustomPrintFontManagement>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportFontPdfService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportPreviewService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportStreamingSource>();
        builder.Services.AddScoped<Infrastructure.Services.IndependentRequestExport>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportOptionsService>();
        builder.Services.AddSingleton<Application.Core.Report_core.Queries.IndependentReportDraftRegistry>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IndependentReportDraftService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IReportParameterTableLookupVerifier,CustomQueryMetadataVerifier>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportParameterTableLookup>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.IReportParameterQueryLookupVerifier,CustomQueryMetadataVerifier>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportParameterQueryLookup>();

        builder.Services.AddScoped<IApplicationDbContext>(provider =>
            provider.GetRequiredService<ApplicationDbContext>());
        
        builder.Services.AddScoped<DapperRepository,DapperRepository>();


        builder.Services.AddScoped<ApplicationDbContextInitialiser>();


        builder.Services.AddAuthentication(options =>
        {
            options.DefaultAuthenticateScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultChallengeScheme = JwtBearerDefaults.AuthenticationScheme;
            options.DefaultScheme = JwtBearerDefaults.AuthenticationScheme;
        }).AddJwtBearer(o =>
        {
            o.TokenValidationParameters = ReportHostConfiguration.JwtValidation(builder.Configuration);
        });

        builder.Services.AddAuthorization();

        builder.Services.AddSingleton(TimeProvider.System);
    }
}