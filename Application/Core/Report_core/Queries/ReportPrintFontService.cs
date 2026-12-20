using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Only called after existing ordinary-report source/output authorization.
// Reuses the pinned registry and organization-scoped custom-font service;
// no renderer or Chromium startup is needed to retrieve bytes.
public sealed record ReportPrintFontPreview(PrintFontDescriptor Descriptor,IndependentPrintFontPreview Font);
public sealed class ReportPrintFontService(IConfiguration configuration,IIndependentPrintFontRegistry? registry=null,
    CustomPrintFontService? custom=null)
{
    private static ServiceExeption Denied()=>new("فونت قالب چاپ معتبر نیست یا در دسترس نیست.");
    private CustomPrintFontService Custom()=>custom??throw Denied();

    public async Task<IReadOnlyList<PrintFontDescriptor>> List(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        var builtIn=registry?.List()??Array.Empty<PrintFontDescriptor>();
        if(!CustomPrintFontReportPolicy.Enabled(configuration))return builtIn;
        var extra=await Custom().ListForReport(ct);
        ct.ThrowIfCancellationRequested();
        return builtIn.Concat(extra).ToArray();
    }

    public async Task<ReportPrintFontPreview> Preview(PrintFontReference reference,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        PrintFontAsset asset;
        if(reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal))
        {
            var selected=await Custom().ResolveForReport(reference,ct);
            asset=new(CustomPrintFontReportPolicy.Project(selected.Descriptor.OrganizationGuid,selected.Descriptor),IndependentPrintFont.FromCustom(selected));
        }
        else asset=(registry??throw Denied()).Resolve(reference);
        IndependentPrintFontRegistryContract.RequireMatch(reference,asset);
        var font=asset.Font;
        var max=configuration.GetValue("ReportExport:Fonts:MaxPreviewBase64Chars",16_000_000);
        if(max is <1024 or >32_000_000||(long)font.RegularBase64.Length+font.BoldBase64.Length>max)throw Denied();
        if(reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal))await Custom().AuthorizeReportUse(ct);
        ct.ThrowIfCancellationRequested();
        return new(asset.Descriptor,new(reference,font.RegularFormat,font.RegularBase64,font.HasBold,
            font.HasBold?font.BoldFormat:null,font.HasBold?font.BoldBase64:null));
    }
}
