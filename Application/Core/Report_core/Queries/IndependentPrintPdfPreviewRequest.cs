using System.Text.Json.Serialization;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentPrintPdfPreviewQuery(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,
    [property:JsonRequired] IndependentPrintSettings? Settings,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentPrintPdfPreviewResult>,ISensitiveRequest;
public sealed record IndependentPrintPdfPreviewResult(Guid ReportGuid,Guid? RevisionGuid,string PdfBase64,bool SampleOnly);

public sealed class IndependentPrintPdfPreviewHandler(IndependentReportLayoutStore store,
    IndependentReportLayoutRuntime runtime,IndependentReportFontPdfService fonts,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration):
    IRequestHandler<IndependentPrintPdfPreviewQuery,IndependentPrintPdfPreviewResult>
{
    private static ServiceExeption Denied()=>new("پیش‌نمایش چاپ گزارش در دسترس نیست یا نسخه آن تغییر کرده است.");

    public async Task<IndependentPrintPdfPreviewResult> Handle(IndependentPrintPdfPreviewQuery r,CancellationToken ct)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("Report:EnableIndependentPrintSettings")||
                !configuration.GetValue<bool>("Report:EnableIndependentPrintPdfPreview")||
                !configuration.GetValue<bool>("ReportExport:Pdf:Enabled"))throw Denied();
        }
        RequireEnabled();
        ct.ThrowIfCancellationRequested();
        if(r.ReportGuid==Guid.Empty||r.ExpectedRevisionGuid==Guid.Empty)throw Denied();
        var settings=r.Settings==null?null:IndependentPrintSettingsContract.Resolve(r.Settings).Settings;
        // Only licensed bundled/archived fonts until custom-font publication is approved.
        if(settings?.Font?.FamilyId.StartsWith("custom-",StringComparison.Ordinal)==true)throw Denied();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        async Task Check()
        {
            RequireEnabled();
            if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            ct.ThrowIfCancellationRequested();
            var saved=await store.Open(r.ReportGuid,r.Inputs,ct);
            if(saved?.RevisionGuid!=r.ExpectedRevisionGuid||policy.Role!=role||
                await external.GetCurrentOrgLocation()!=org)throw Denied();
            RequireEnabled();
            ct.ThrowIfCancellationRequested();
        }
        await Check();
        var preview=await runtime.Preview(r.ReportGuid,r.Inputs,ct);
        if(preview.ReportGuid!=r.ReportGuid||preview.RevisionGuid!=r.ExpectedRevisionGuid)throw Denied();
        var document=IndependentPrintPdfPreview.Build(preview,settings,ct);
        await Check();
        var pdf=await fonts.RenderAsync(document,ct);
        var max=configuration.GetValue("ReportExport:Pdf:MaxPreviewBytes",8_000_000);
        if(max is <1024 or >32_000_000||pdf.Length>max||pdf.Length<5||!pdf.AsSpan(0,5).SequenceEqual("%PDF-"u8))
            throw Denied();
        await Check();
        return new(r.ReportGuid,r.ExpectedRevisionGuid,Convert.ToBase64String(pdf),true);
    }
}
