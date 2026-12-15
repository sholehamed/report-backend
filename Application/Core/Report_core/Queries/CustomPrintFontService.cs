using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Not mapped to HTTP. Scope is obtained only from existing identity services.
public sealed class CustomPrintFontService(ReportFieldPolicy policy,ExternalService external,
    IConfiguration configuration,IPrintFontSanitizer sanitizer,ICustomPrintFontStorage storage)
{
    private sealed record Scope(Guid Organization,Guid Role);

    private async Task<Scope> CurrentScope()
    {
        if(!configuration.GetValue<bool>("ReportExport:Fonts:EnableCustomAuthoring"))
            throw CustomPrintFontContract.Denied();
        var role=policy.Role;
        if(!role.HasValue||role.Value==Guid.Empty||
            !configuration.GetSection("ReportExport:Fonts:AuthorRoles").GetChildren()
                .Any(c=>Guid.TryParse(c.Value,out var id)&&id==role.Value))
            throw CustomPrintFontContract.Denied();
        var organization=await external.GetCurrentOrgLocation();
        if(organization==Guid.Empty)throw CustomPrintFontContract.Denied();
        return new(organization,role.Value);
    }

    public async Task<CustomPrintFontDescriptor> Create(string displayName,string licenseDeclaration,
        bool confirmsEmbeddingRights,Stream regular,Stream? bold,CancellationToken ct=default)
        =>await Save(null,displayName,licenseDeclaration,confirmsEmbeddingRights,regular,bold,ct);

    public async Task<CustomPrintFontDescriptor> AddVersion(PrintFontReference previous,string displayName,
        string licenseDeclaration,bool confirmsEmbeddingRights,Stream regular,Stream? bold,CancellationToken ct=default)
    {
        CustomPrintFontContract.CheckReference(previous);
        return await Save(previous,displayName,licenseDeclaration,confirmsEmbeddingRights,regular,bold,ct);
    }

    private async Task<CustomPrintFontDescriptor> Save(PrintFontReference? previous,string displayName,
        string licenseDeclaration,bool confirmsEmbeddingRights,Stream regular,Stream? bold,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(!confirmsEmbeddingRights||regular==null||string.IsNullOrWhiteSpace(displayName)||
            displayName.Length>256||displayName.Any(char.IsControl)||
            string.IsNullOrWhiteSpace(licenseDeclaration)||licenseDeclaration.Length>2048||
            licenseDeclaration.Any(char.IsControl))throw CustomPrintFontContract.Denied();
        var scope=await CurrentScope();
        var family=Guid.NewGuid();
        if(previous!=null)
        {
            _=storage.Resolve(scope.Organization,previous);
            family=CustomPrintFontContract.ParseFamily(previous);
        }
        var r=await sanitizer.SanitizeAsync(regular,ct);
        PersianPrintFontCoverage.Require(r);
        var b=bold==null?null:await sanitizer.SanitizeAsync(bold,ct);
        if(b!=null)PersianPrintFontCoverage.Require(b);
        ct.ThrowIfCancellationRequested();
        if(await CurrentScope()!=scope)throw CustomPrintFontContract.Denied();
        ct.ThrowIfCancellationRequested();
        return storage.Retain(scope.Organization,scope.Role,family,displayName,licenseDeclaration,r,b);
    }

    public async Task<IReadOnlyList<CustomPrintFontDescriptor>> List(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var scope=await CurrentScope();
        var result=storage.List(scope.Organization,ct);
        if(await CurrentScope()!=scope)throw CustomPrintFontContract.Denied();
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<CustomPrintFontAsset> Resolve(PrintFontReference reference,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var scope=await CurrentScope();
        var result=storage.Resolve(scope.Organization,reference);
        if(await CurrentScope()!=scope)throw CustomPrintFontContract.Denied();
        ct.ThrowIfCancellationRequested();
        return result;
    }
}
