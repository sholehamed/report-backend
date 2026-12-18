using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Common.Utility.Security;
using Application.Core.SqlDatabase_core;
using Application.Repository;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Data;

public sealed class CatalogConnectionAdministration(IApplicationDbContext db,CatalogQueryConnectionResolver resolver,
    IConfiguration configuration,IHostEnvironment environment,ExternalService external,AuthService auth,IHttpContextAccessor accessor)
    :ICatalogConnectionAdministration
{
    private static ServiceExeption Denied()=>new("مدیریت اتصال اختصاصی برای نقش جاری در دسترس نیست.");

    public CatalogConnectionAccess Access()
    {
        if(!CatalogQueryConnectionResolver.Enabled(configuration))return new(false,false,false);
        try
        {
            if(accessor.HttpContext?.User.Identity?.IsAuthenticated!=true||auth.GetUserGUID()==Guid.Empty)
                return new(true,false,false);
            var role=external.GetCurrentRoleGuid();
            var allowed=configuration.GetSection(CatalogQueryConnectionResolver.Prefix+"AdminRoles").GetChildren().ToArray();
            var authorized=role!=Guid.Empty&&allowed.Any(c=>Guid.TryParse(c.Value,out var id)&&id==role);
            // The previously protected local identity mode has exactly one real,
            // configured role; demo/mock tokens are not an administrator here.
            if(!authorized&&allowed.Length==0)
            {
                var local=LocalDevelopmentIdentity.Resolve(accessor.HttpContext,environment,configuration);
                authorized=local!=null&&local.RoleGuid==role&&local.UserGuid==auth.GetUserGUID();
            }
            return new(true,authorized,authorized&&resolver.TrustAllowed);
        }
        catch(ServiceExeption){return new(true,false,false);}
    }

    private Guid RequireAdmin()
    {
        if(!Access().CanManage)throw Denied();
        var user=auth.GetUserGUID();
        if(user==Guid.Empty)throw Denied();
        return user;
    }

    private async Task<SqlDatabase> Catalog(Guid id,CancellationToken ct)
        =>id==Guid.Empty?throw Denied():
            await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(x=>x.GUID==id&&!x.IsDelete,ct)
                ??throw Denied();

    private CatalogConnectionSettings Settings(SqlDatabase catalog,CatalogQueryConnection? stored)=>
        new(catalog.GUID,catalog.EnName,stored!=null?"stored":
            !string.IsNullOrWhiteSpace(CatalogQueryConnectionResolver.Legacy(configuration,catalog.GUID))?"configuration":"none",
            stored?.Server,stored?.Port,stored?.Username,stored?.TrustServerCertificate??false,stored?.Version);

    public async Task<CatalogConnectionSettings> Read(Guid catalog,CancellationToken ct)
    {
        RequireAdmin();
        var entity=await Catalog(catalog,ct);
        return Settings(entity,await resolver.Stored(catalog,ct));
    }

    private (CatalogQueryConnection Row,string Password) Prepare(SqlDatabase catalog,CatalogQueryConnection? previous,
        CatalogConnectionInput input,Guid user)
    {
        if(input==null||input.ExpectedVersion!=previous?.Version)
            throw new ServiceExeption("تنظیمات اتصال تغییر کرده است؛ ابتدا صفحه را بازخوانی کنید.");
        var row=new CatalogQueryConnection{
            CatalogGuid=catalog.GUID,DatabaseName=catalog.EnName,Server=input.Server??"",Port=input.Port,
            Username=input.Username??"",TrustServerCertificate=input.TrustServerCertificate,
            UpdatedBy=user,UpdatedUtc=DateTime.UtcNow,Version=Guid.NewGuid()
        };
        resolver.Validate(row);
        var password=input.Password;
        if(string.IsNullOrEmpty(password))
        {
            if(previous==null||previous.DatabaseName!=row.DatabaseName||previous.Server!=row.Server||
                previous.Port!=row.Port||previous.Username!=row.Username||
                previous.TrustServerCertificate!=row.TrustServerCertificate)
                throw new ServiceExeption("برای اتصال جدید یا تغییر مشخصات اتصال، رمز جدید را وارد کنید.");
            password=resolver.Unprotect(previous);
        }
        if(password.Length>256)throw CatalogQueryConnectionResolver.Unavailable();
        return (row,password);
    }

    private async Task Probe(CatalogQueryConnection row,string password,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(15));
        try
        {
            await using var connection=await CustomQueryMetadataVerifier.OpenRestrictedConnection(
                resolver.Build(row,password),row.DatabaseName,budget.Token,explainPermissions:true);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(ServiceExeption ex) when(ex.Message==CustomQueryMetadataVerifier.ExcessiveSqlPermissions){throw;}
        catch(Exception){throw new ServiceExeption("تست اتصال ناموفق بود؛ آدرس، گواهی، رمز و دسترسی خواندن SQL را بررسی کنید.");}
    }

    public async Task<CatalogConnectionTestResult> Test(Guid catalog,CatalogConnectionInput input,CancellationToken ct)
    {
        var user=RequireAdmin();
        var entity=await Catalog(catalog,ct);
        var candidate=Prepare(entity,await resolver.Stored(catalog,ct),input,user);
        await Probe(candidate.Row,candidate.Password,ct);
        return new(true);
    }

    public async Task<CatalogConnectionSettings> Save(Guid catalog,CatalogConnectionInput input,CancellationToken ct)
    {
        var user=RequireAdmin();
        var entity=await Catalog(catalog,ct);
        var previous=await resolver.Stored(catalog,ct,true);
        var candidate=Prepare(entity,previous,input,user);
        candidate.Row.ProtectedPassword=resolver.Protect(candidate.Row,candidate.Password);
        // Never persist an unverified or elevated login. Existing report
        // permissions and object/column checks remain separate at execution.
        await Probe(candidate.Row,candidate.Password,ct);
        RequireAdmin();
        if(previous==null)db.CatalogQueryConnection.Add(candidate.Row);
        else
        {
            previous.DatabaseName=candidate.Row.DatabaseName;previous.Server=candidate.Row.Server;
            previous.Port=candidate.Row.Port;previous.Username=candidate.Row.Username;
            previous.TrustServerCertificate=candidate.Row.TrustServerCertificate;
            previous.ProtectedPassword=candidate.Row.ProtectedPassword;
            previous.Version=candidate.Row.Version;previous.UpdatedBy=user;previous.UpdatedUtc=candidate.Row.UpdatedUtc;
        }
        try{await db.SaveChangesAsync(ct);}
        catch(DbUpdateException){throw new ServiceExeption("ذخیره اتصال ناموفق بود؛ ساختار دیتابیس و تغییر همزمان را بررسی کنید.");}
        return Settings(entity,candidate.Row);
    }
}
