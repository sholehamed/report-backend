using System.Text.Json.Serialization;
using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentPrintSettingsSaveCommand(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,
    [property:JsonRequired] IndependentPrintSettings? Settings,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentPrintFontListQuery(Guid ReportGuid,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentPrintFontCatalog>,ISensitiveRequest;
public sealed record IndependentPrintFontPreviewQuery(Guid ReportGuid,PrintFontReference Reference,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentPrintFontPreview>,ISensitiveRequest;
public sealed record IndependentPrintFontCatalog(IReadOnlyList<PrintFontDescriptor> Fonts);
public sealed record IndependentPrintFontPreview(PrintFontReference Reference,string RegularFormat,
    string RegularBase64,bool HasBold,string? BoldFormat,string? BoldBase64);

public sealed class IndependentPrintSettingsHandler(IndependentReportLayoutStore store,
    IIndependentPrintFontRegistry registry,IndependentReportFontPdfService fonts,IConfiguration configuration):
    IRequestHandler<IndependentPrintSettingsSaveCommand,IndependentLayoutState>,
    IRequestHandler<IndependentPrintFontListQuery,IndependentPrintFontCatalog>,
    IRequestHandler<IndependentPrintFontPreviewQuery,IndependentPrintFontPreview>
{
    private static ServiceExeption Denied()=>new("تنظیمات چاپ یا فونت در دسترس نیست.");

    private void RequireEnabled()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentPrintSettings"))throw Denied();
    }

    private async Task Authorize(Guid report,IReadOnlyList<ReportParameterInput>? inputs,CancellationToken ct)
    {
        RequireEnabled();
        // Open verifies current role, organization, source permissions and the
        // saved report schema, even when no layout has been created yet.
        _=await store.Open(report,inputs,ct);
        RequireEnabled();
        ct.ThrowIfCancellationRequested();
    }

    public async Task<IndependentLayoutState> Handle(IndependentPrintSettingsSaveCommand r,CancellationToken ct)
    {
        RequireEnabled();
        var saved=await store.SavePrintSettings(r.ReportGuid,r.ExpectedRevisionGuid,r.Settings,r.Inputs,ct);
        return new(saved.ReportGuid,saved.RevisionGuid,saved.Document);
    }

    public async Task<IndependentPrintFontCatalog> Handle(IndependentPrintFontListQuery r,CancellationToken ct)
    {
        await Authorize(r.ReportGuid,r.Inputs,ct);
        // Preserve the original built-in catalog path when custom use is disabled.
        var listed=CustomPrintFontReportPolicy.Enabled(configuration)
            ?await fonts.ListForReport(ct):registry.List();
        await Authorize(r.ReportGuid,r.Inputs,ct);
        await fonts.RequireReportFontAccess(listed.FirstOrDefault(x=>!x.BuiltIn)?.Reference,ct);
        return new(listed);
    }

    public async Task<IndependentPrintFontPreview> Handle(IndependentPrintFontPreviewQuery r,CancellationToken ct)
    {
        await Authorize(r.ReportGuid,r.Inputs,ct);
        if(r.Reference==null)throw Denied();
        if(r.Reference.FamilyId?.StartsWith("custom-",StringComparison.Ordinal)==true&&
            !CustomPrintFontReportPolicy.Enabled(configuration))throw Denied();
        var font=await fonts.ResolveAsync(r.Reference,ct);
        // Bound the font-only JSON response; not a report data or row limit.
        var max=configuration.GetValue("ReportExport:Fonts:MaxPreviewBase64Chars",16_000_000);
        if(max is <1024 or >32_000_000||
            (long)font.RegularBase64.Length+font.BoldBase64.Length>max)throw Denied();
        await Authorize(r.ReportGuid,r.Inputs,ct);
        await fonts.RequireReportFontAccess(r.Reference,ct);
        return new(r.Reference,font.RegularFormat,font.RegularBase64,font.HasBold,
            font.HasBold?font.BoldFormat:null,font.HasBold?font.BoldBase64:null);
    }
}
