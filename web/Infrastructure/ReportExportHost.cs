using Application.Core.Report_core.Queries;
using Application.Repository;
using Infrastructure;
using Infrastructure.Data;
using Infrastructure.Services;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Npgsql;
using System.Security.Cryptography;
using System.Text;

namespace web.Infrastructure;

/// <summary>Composition for the real localhost database, never a production Identity bypass.</summary>
public static class ReportExportHost
{
    private static readonly (string Key,string Directory)[] PrivatePaths =
    [
        ("ReportExport:Jobs:Storage:Root","artifacts"),
        ("ReportExport:Jobs:Renderer:Root","render"),
        ("ReportExport:Jobs:Spool:Root","spool"),
        ("ReportExport:Jobs:StreamingPdf:WorkingRoot","pdf"),
        ("ReportExport:Fonts:Storage:Root","fonts"),
        ("ReportExport:Fonts:Sanitizer:WorkRoot","font-work")
    ];

    public static void Configure(WebApplicationBuilder builder,LocalDevelopmentIdentityHost? local)
    {
        // Production must install both authoritative company adapters. The
        // mapped endpoints fail closed with no services until that happens.
        if(local==null&&(!builder.Services.Any(x=>x.ServiceType==typeof(IIndependentExportIdentityAuthority))||
                         !builder.Services.Any(x=>x.ServiceType==typeof(IIndependentExportAuthenticatedCaller))))return;

        var options=new DbContextOptionsBuilder<ApplicationDbContext>();
        string databaseIdentity;
        // Match the existing metadata provider, without request audit interceptors.
        switch(Environment.GetEnvironmentVariable("DbType")??"1")
        {
            case "2":
                var sql=ReportHostConfiguration.RequireSqlServerConnectionString(builder.Configuration);
                var sqlInfo=new SqlConnectionStringBuilder(sql);
                options.UseSqlServer(sql);
                databaseIdentity="sqlserver|"+sqlInfo.DataSource+"|"+sqlInfo.InitialCatalog;
                break;
            case "1":
                var pg=new NpgsqlConnectionStringBuilder{
                    Host=Environment.GetEnvironmentVariable("DataBaseServer")??"",
                    Port=int.TryParse(Environment.GetEnvironmentVariable("DataBasePort"),out var port)?port:5432,
                    Database="ASD_Report",Username=Environment.GetEnvironmentVariable("DataBaseUsername")??"",
                    Password=Environment.GetEnvironmentVariable("DataBasePassword")??""
                };
                options.UseNpgsql(pg.ConnectionString);
                AppContext.SetSwitch("Npgsql.EnableLegacyTimestampBehavior",true);
                databaseIdentity="postgresql|"+pg.Host+"|"+pg.Port+"|"+pg.Database;
                break;
            default: throw new InvalidOperationException("Unsupported report metadata DbType.");
        }

        IndependentExportOwner? restriction=null;
        if(local!=null)
        {
            if(!builder.Environment.IsDevelopment())throw new InvalidOperationException("Local export Identity requires Development.");
            var actor=local.Actor;
            restriction=new(actor.UserGuid,actor.RoleGuid,actor.OrgLocationGuid);
            builder.Services.AddSingleton(local);
            builder.Services.AddScoped<LocalExportIdentity>();
            builder.Services.AddScoped<IIndependentExportIdentityAuthority>(sp=>sp.GetRequiredService<LocalExportIdentity>());
            builder.Services.AddScoped<IIndependentExportAuthenticatedCaller>(sp=>sp.GetRequiredService<LocalExportIdentity>());
            // Default storage belongs to this user profile, this database and
            // this explicit actor; no paths or secrets are accepted from HTTP.
            PrepareLocalDirectories(builder.Configuration,databaseIdentity,restriction);
        }
        builder.Services.AddIndependentExportJobRuntime(options.Options,restriction);
        builder.Services.AddIndependentExportJobHostedProcessing();
    }

    private static void PrepareLocalDirectories(IConfiguration config,string databaseIdentity,IndependentExportOwner owner)
    {
        var profile=Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if(string.IsNullOrWhiteSpace(profile)||!Path.IsPathFullyQualified(profile))
            throw new InvalidOperationException("A private local application data directory is required.");
        var key=Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(
            databaseIdentity+"|"+owner.User+"|"+owner.Role+"|"+owner.Organization))).ToLowerInvariant();
        var root=Path.Combine(profile,"ReportBuilder","LocalRuntime",key);
        foreach(var (setting,directory) in PrivatePaths)
        {
            if(!string.IsNullOrWhiteSpace(config[setting]))continue; // Operator-managed location.
            var path=Path.Combine(root,directory);
            // Reject linked ancestors before and after creating private defaults.
            RequireUnlinked(path);
            if(OperatingSystem.IsLinux())Directory.CreateDirectory(path,UnixFileMode.UserRead|UnixFileMode.UserWrite|UnixFileMode.UserExecute);
            else Directory.CreateDirectory(path);
            RequireUnlinked(path);
            config[setting]=path;
        }
    }

    private static void RequireUnlinked(string path)
    {
        for(DirectoryInfo? part=new(path);part!=null;part=part.Parent)
        {
            part.Refresh();
            if(part.LinkTarget!=null||(part.Exists&&(part.Attributes&FileAttributes.ReparsePoint)!=0))
                throw new InvalidOperationException("Local report storage cannot use linked directories.");
        }
    }
}

/// <summary>Single server-configured operator on the explicit loopback development host.</summary>
public sealed class LocalExportIdentity(LocalDevelopmentIdentityHost host,IHttpContextAccessor accessor,
    IConfiguration configuration,IHostEnvironment environment):IIndependentExportIdentityAuthority,IIndependentExportAuthenticatedCaller
{
    private IndependentExportOwner? Current()
    {
        if(!environment.IsDevelopment()||!LocalDevelopmentIdentity.Enabled(configuration))return null;
        var actor=host.Actor;
        bool Matches(string key,Guid id)=>Guid.TryParse(configuration["Report:LocalIdentity:"+key],out var current)&&current==id;
        if(!Matches("UserGuid",actor.UserGuid)||!Matches("RoleGuid",actor.RoleGuid)||!Matches("OrgLocationGuid",actor.OrgLocationGuid))return null;
        return new(actor.UserGuid,actor.RoleGuid,actor.OrgLocationGuid);
    }

    public Task<IndependentExportOwner?> ResolveCurrent(IndependentExportOwner requested,
        IndependentExportAccessOperation operation,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var current=Current();
        return Task.FromResult(Enum.IsDefined(operation)&&current==requested?current:null);
    }

    public Task<IndependentExportOwner?> Resolve(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var context=accessor.HttpContext;
        var actor=LocalDevelopmentIdentity.Resolve(context,environment,configuration);
        var owner=Current();
        if(context?.User.Identity?.IsAuthenticated!=true||actor==null||owner==null||
            actor.UserGuid!=owner.User||actor.RoleGuid!=owner.Role||actor.OrgLocationGuid!=owner.Organization||
            !Guid.TryParse(context.User.FindFirst("Id")?.Value,out var user)||user!=owner.User)
            return Task.FromResult<IndependentExportOwner?>(null);
        return Task.FromResult<IndependentExportOwner?>(owner);
    }
}
