using Application.Common.Utility.Security;
using Infrastructure.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Design;
using ReportHost = global::Infrastructure.ReportHostConfiguration;

namespace web.Infrastructure;

/// <summary>EF tooling only; does not initialize the application, listeners, Identity or audit services.</summary>
public sealed class ApplicationDbContextDesignTimeFactory : IDesignTimeDbContextFactory<ApplicationDbContext>
{
    public ApplicationDbContext CreateDbContext(string[] args)
    {
        var environment=Environment.GetEnvironmentVariable("DOTNET_ENVIRONMENT")
            ?? Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT") ?? "Production";
        var config=new ConfigurationBuilder()
            .SetBasePath(FindWebProjectDirectory())
            .AddJsonFile("appsettings.json",optional:true)
            .AddJsonFile($"appsettings.{environment}.json",optional:true)
            .AddEnvironmentVariables()
            .Build();
        return CreateForConfiguration(config);
    }

    // The existing migration assembly contains SQL Server migrations and one
    // SQL Server snapshot. Never scaffold a different provider against it.
    public static ApplicationDbContext CreateForConfiguration(IConfiguration configuration)
    {
        if(configuration["DbType"]!="2")
            throw new InvalidOperationException("Set DbType=2 explicitly for the existing SQL Server migrations. PostgreSQL runtime is unchanged; it needs a separate migrations snapshot.");
        var cs=ReportHost.RequireSqlServerConnectionString(configuration);
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(cs).Options;
        return new ApplicationDbContext(options,new AuthService(new HttpContextAccessor()));
    }

    private static string FindWebProjectDirectory()
    {
        // PMC may run from the solution root, dotnet ef from Infrastructure or web.
        for(DirectoryInfo? directory=new(Directory.GetCurrentDirectory());directory!=null;directory=directory.Parent)
        {
            if(File.Exists(Path.Combine(directory.FullName,"web.csproj"))) return directory.FullName;
            var webDirectory=Path.Combine(directory.FullName,"web");
            if(File.Exists(Path.Combine(webDirectory,"web.csproj"))) return webDirectory;
        }
        // EF may execute from the compiled startup assembly; ASP.NET copies appsettings there.
        return AppContext.BaseDirectory;
    }
}
