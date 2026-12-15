using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Not mapped to HTTP. Scope is obtained only from existing identity services.
public sealed class CustomPrintFontService(ReportFieldPolicy policy,ExternalService external,
    IConfiguration configuration,IPrintFontSanitizer sanitizer,ICustomPrintFontStorage storage)
{
    private async Task<CustomPrintFontScope> CurrentScope()
    {
        CustomPrintFontAuthorization.RequireAuthoringEnabled(configuration);
        var role=CustomPrintFontAuthorization.RequireAuthorRole(configuration,policy.Role);
        var organization=await external.GetCurrentOrgLocation();
        return CustomPrintFontAuthorization.RequireScope(configuration,role,organization);
    }

    private async Task<CustomPrintFontScope?> ReportScope()
    {
        if(!CustomPrintFontReportPolicy.Enabled(configuration))return null;
        var role=policy.Role;
        if(!CustomPrintFontReportPolicy.AllowsRole(configuration,role))return null;
        var organization=await external.GetCurrentOrgLocation();
        return CustomPrintFontReportPolicy.RequireScope(configuration,role,organization);
    }

    private async Task<CustomPrintFontScope> RequireReportScope()
        =>await ReportScope()??throw CustomPrintFontContract.Denied();

    public async Task AuthorizeReportUse(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        _=await RequireReportScope();
        ct.ThrowIfCancellationRequested();
    }

    // Only the report-authorized orchestration may call these read-only methods.
    public async Task<IReadOnlyList<PrintFontDescriptor>> ListForReport(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var scope=await ReportScope();
        if(scope==null)return Array.Empty<PrintFontDescriptor>();
        var result=storage.List(scope.Organization,ct)
            .Select(d=>CustomPrintFontReportPolicy.Project(scope.Organization,d)).ToArray();
        CustomPrintFontAuthorization.RequireUnchanged(scope,await RequireReportScope());
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<CustomPrintFontAsset> ResolveForReport(PrintFontReference reference,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        CustomPrintFontContract.CheckReference(reference);
        var scope=await RequireReportScope();
        var result=storage.Resolve(scope.Organization,reference);
        CustomPrintFontContract.CheckDescriptor(scope.Organization,reference,result.Descriptor);
        CustomPrintFontAuthorization.RequireUnchanged(scope,await RequireReportScope());
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task Authorize(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        _=await CurrentScope();
        ct.ThrowIfCancellationRequested();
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
        CustomPrintFontAuthorization.RequireUnchanged(scope,await CurrentScope());
        ct.ThrowIfCancellationRequested();
        return storage.Retain(scope.Organization,scope.Role,family,displayName,licenseDeclaration,r,b);
    }

    public async Task<IReadOnlyList<CustomPrintFontDescriptor>> List(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var scope=await CurrentScope();
        var result=storage.List(scope.Organization,ct);
        CustomPrintFontAuthorization.RequireUnchanged(scope,await CurrentScope());
        ct.ThrowIfCancellationRequested();
        return result;
    }

    public async Task<CustomPrintFontAsset> Resolve(PrintFontReference reference,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var scope=await CurrentScope();
        var result=storage.Resolve(scope.Organization,reference);
        CustomPrintFontAuthorization.RequireUnchanged(scope,await CurrentScope());
        ct.ThrowIfCancellationRequested();
        return result;
    }
}
