using Application.Common.Behaviours;
using Application.Common.Extensions;
using Application.Common.Utility.Security;
using Microsoft.Extensions.Hosting;
using System.Reflection;

namespace Microsoft.Extensions.DependencyInjection;

public static class DependencyInjection
{
    public static void AddApplicationServices(this IHostApplicationBuilder builder)
    {

        builder.Services.AddAutoMapper(Assembly.GetExecutingAssembly());

        builder.Services.AddValidatorsFromAssembly(Assembly.GetExecutingAssembly());
        
        builder.Services.AddScoped<AuthService, AuthService>();
        builder.Services.AddScoped<Application.Core.Permission_core.PermissionScopeReader>();
        builder.Services.AddScoped<Application.Core.Permission_core.ReportFieldPolicy>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.SqlSourceMetadata>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.OutputDesignService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.OutputColumnsService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportResultService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportChartService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportFilterService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportExportService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.ReportPrintFontService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.SemanticDesignerService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.DesignerSettingsService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.RelatedSelectionService>();
        builder.Services.AddScoped<Application.Core.Report_core.Queries.CustomQueryDraftStore>();

        builder.Services.AddRepositories(Assembly.GetExecutingAssembly());

        builder.Services.AddMediatR(cfg =>
        {
            cfg.RegisterServicesFromAssembly(Assembly.GetExecutingAssembly());
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(UnhandledExceptionBehaviour<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(ValidationBehaviour<,>));
            cfg.AddBehavior(typeof(IPipelineBehavior<,>), typeof(PerformanceBehaviour<,>));
        });
   
    }
}