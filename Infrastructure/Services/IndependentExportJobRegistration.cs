using Application.Common.Utility.Security;
using Application.Core.Report_core.Queries;
using Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Services;

// A dedicated metadata context owned by each operation scope; never resolve
// the request ApplicationDbContext or its audit interceptors for export jobs.
public sealed class IndependentExportJobMetadataContext : IAsyncDisposable, IDisposable
{
    private sealed class EmptyAccessor : IHttpContextAccessor
    {
        public HttpContext? HttpContext { get=>null; set=>throw new InvalidOperationException("Export metadata has no HTTP context."); }
    }

    public IndependentExportJobMetadataContext(DbContextOptions<ApplicationDbContext> options)
        =>Db=new ApplicationDbContext(options,new AuthService(new EmptyAccessor()));

    internal ApplicationDbContext Db {get;}
    public Guid InstanceId=>Db.ContextId.InstanceId;
    public void Dispose()=>Db.Dispose();
    public ValueTask DisposeAsync()=>Db.DisposeAsync();
}

public static class IndependentExportJobRegistration
{
    // Explicit composition root only. Do not call from legacy registration.
    // The operator supplies standalone provider options (no audit interceptors,
    // retrying execution strategy, or request-bound dependencies), verified
    // Identity adapters and the shared font/browser services.
    public static IServiceCollection AddIndependentExportJobRuntime(this IServiceCollection services,
        DbContextOptions<ApplicationDbContext> standaloneOptions,IndependentExportOwner? restrictedOwner=null)
    {
        ArgumentNullException.ThrowIfNull(standaloneOptions);
        var core=standaloneOptions.FindExtension<CoreOptionsExtension>();
        if(core?.Interceptors?.Any()==true)
            throw new ArgumentException("Export runtime requires standalone options without interceptors.",nameof(standaloneOptions));
        services.TryAddSingleton<TimeProvider>(TimeProvider.System);
        services.TryAddSingleton(sp=>IndependentExportQueuePolicy.Load(sp.GetRequiredService<IConfiguration>()));
        services.AddScoped(_=>new IndependentExportJobMetadataContext(standaloneOptions));
        services.AddScoped(sp=>new IndependentExportJobRepository(
            sp.GetRequiredService<IndependentExportJobMetadataContext>().Db,
            sp.GetRequiredService<TimeProvider>(),sp.GetRequiredService<IndependentExportQueuePolicy>(),restrictedOwner));
        services.AddScoped(sp=>new IndependentExportJobScopeFactory(standaloneOptions,
            sp.GetRequiredService<IIndependentExportIdentityAuthority>(),sp.GetRequiredService<IHostEnvironment>(),
            sp.GetRequiredService<IConfiguration>(),sp.GetRequiredService<IIndependentPrintFontRegistry>(),
            sp.GetRequiredService<IPrintFontSanitizer>(),sp.GetRequiredService<ICustomPrintFontStorage>(),
            sp.GetRequiredService<IIndependentReportPdfRenderer>()));
        services.AddScoped<IIndependentExportJobScopeFactory>(sp=>sp.GetRequiredService<IndependentExportJobScopeFactory>());
        services.AddScoped<IIndependentExportJobPinning>(sp=>sp.GetRequiredService<IndependentExportJobScopeFactory>());
        services.AddScoped<IndependentExportArtifactStorage>();
        services.AddScoped<IndependentExportJobAdmission>();
        services.AddScoped<IndependentExportJobManagement>();
        services.AddScoped<IndependentExportWorker>();
        services.AddScoped<IndependentExportRetention>();
        services.AddScoped<IndependentExportMaintenance>();
        return services;
    }

    // Separate opt-in: registration alone does not start processing. Hosted
    // loops require their own default-off gates at runtime.
    public static IServiceCollection AddIndependentExportJobHostedProcessing(this IServiceCollection services)
    {
        services.AddHostedService<IndependentExportJobHostedService>();
        return services;
    }
}
