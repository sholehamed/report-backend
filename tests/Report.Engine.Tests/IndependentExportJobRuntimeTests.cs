using Application.Core.Report_core.Queries;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Report.Engine.Tests;

public sealed class IndependentExportJobRuntimeTests
{
    private static DbContextOptionsBuilder<ApplicationDbContext> Options()
        =>new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(
            "Server=localhost;Database=export_runtime_fixture;Integrated Security=true;TrustServerCertificate=true");

    private sealed class AuditProbe:SaveChangesInterceptor {}

    [Fact]
    public async Task RuntimeRegistrationOwnsSeparateScopedMetadataAndDoesNotStartHosting()
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection().Build();
        var services=new ServiceCollection();
        services.AddSingleton<IConfiguration>(config);
        services.AddIndependentExportJobRuntime(Options().Options);
        Assert.DoesNotContain(services,d=>d.ServiceType==typeof(IHostedService));
        Assert.DoesNotContain(services,d=>d.ServiceType==typeof(ApplicationDbContext));
        Assert.DoesNotContain(services,d=>d.ServiceType==typeof(IIndependentExportAuthenticatedCaller));
        Assert.DoesNotContain(services,d=>d.ServiceType==typeof(IIndependentExportIdentityAuthority));
        await using var provider=services.BuildServiceProvider(new ServiceProviderOptions{ValidateScopes=true});
        await using var first=provider.CreateAsyncScope();
        await using var second=provider.CreateAsyncScope();
        var a=first.ServiceProvider.GetRequiredService<IndependentExportJobMetadataContext>();
        var b=second.ServiceProvider.GetRequiredService<IndependentExportJobMetadataContext>();
        Assert.NotEqual(a.InstanceId,b.InstanceId);
        Assert.Same(a,first.ServiceProvider.GetRequiredService<IndependentExportJobMetadataContext>());
        Assert.NotSame(first.ServiceProvider.GetRequiredService<IndependentExportJobRepository>(),
            second.ServiceProvider.GetRequiredService<IndependentExportJobRepository>());
        Assert.Same(first.ServiceProvider.GetRequiredService<IndependentExportQueuePolicy>(),
            second.ServiceProvider.GetRequiredService<IndependentExportQueuePolicy>());
        Assert.NotNull(first.ServiceProvider.GetRequiredService<IndependentExportMaintenance>());
        // No permissive default identity implementation.
        Assert.Throws<InvalidOperationException>(()=>first.ServiceProvider.GetRequiredService<IndependentExportWorker>());
        Assert.Throws<InvalidOperationException>(()=>first.ServiceProvider.GetRequiredService<IndependentExportJobAdmission>());
    }

    [Fact]
    public void StandaloneOptionsRejectAuditInterceptorsAndHostingRequiresExplicitOptIn()
    {
        var services=new ServiceCollection();
        Assert.Throws<ArgumentException>(()=>services.AddIndependentExportJobRuntime(
            Options().AddInterceptors(new AuditProbe()).Options));
        services.AddIndependentExportJobRuntime(Options().Options);
        services.AddIndependentExportJobHostedProcessing();
        services.AddIndependentExportJobHostedProcessing();
        var hosted=Assert.Single(services.Where(d=>d.ServiceType==typeof(IHostedService)));
        Assert.Equal(typeof(IndependentExportJobHostedService),hosted.ImplementationType);
    }

    private sealed class NoScopeFactory:IServiceScopeFactory
    {
        public int Calls;
        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref Calls);
            throw new InvalidOperationException("Disabled loops must not resolve scopes.");
        }
    }

    [Theory]
    [InlineData(false,true,true)]
    [InlineData(true,false,true)]
    [InlineData(true,true,false)]
    public async Task HostedLoopsDoNotResolveAnyScopeUntilAllRequiredFlagsAreEnabled(
        bool jobs,bool storage,bool loops)
    {
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>
        {
            ["ReportExport:Jobs:Enabled"]=jobs.ToString(),
            ["ReportExport:Jobs:Storage:Enabled"]=storage.ToString(),
            ["ReportExport:Jobs:Worker:Enabled"]=loops.ToString(),
            ["ReportExport:Jobs:Maintenance:Enabled"]=loops.ToString(),
            ["ReportExport:Jobs:Renderer:Enabled"]="true"
        }).Build();
        var scopes=new NoScopeFactory();
        using var hosted=new IndependentExportJobHostedService(scopes,config,TimeProvider.System,
            NullLogger<IndependentExportJobHostedService>.Instance);
        using var timeout=new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await hosted.StartAsync(timeout.Token);
        await hosted.StopAsync(timeout.Token);
        Assert.Equal(0,scopes.Calls);
    }
}
