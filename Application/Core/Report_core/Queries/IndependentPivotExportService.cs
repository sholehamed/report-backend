using System.Text.Json;
using Application.Common.Exceptions;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentPivotDownload(Guid ReportGuid,Guid RevisionGuid,Guid DatasetGuid,
    string Format,string ContentType,string FileName,byte[] Bytes);

// Only the explicit verified non-HTTP identity scope may execute this service.
// A caller supplies logical inputs and an observed revision, never data or settings.
public sealed class IndependentPivotExportService(IndependentExportExecutionScope identity,ExternalService external,
    IndependentReportLayoutStore layouts,IndependentReportLayoutRuntime runtime,
    IndependentReportFontPdfService fonts,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("خروجی جدول متقاطع در دسترس نیست یا نسخه آن تغییر کرده است.");
    public static bool Enabled(IConfiguration configuration)=>
        configuration.GetValue<bool>("ReportExport:Pivot:Enabled")&&
        configuration.GetValue<bool>("Report:EnableIndependentLayoutExport")&&
        configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")&&
        configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")&&
        configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals");

    public async Task<IndependentPivotDownload> Render(Guid report,Guid revision,Guid dataset,string format,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(report==Guid.Empty||revision==Guid.Empty||dataset==Guid.Empty||format is not ("csv" or "xlsx" or "pdf"))throw Denied();
        var inputs=supplied==null?null:IndependentExportJobRequest.SnapshotInputs(supplied);
        var owner=identity.Owner;
        void RequireEnabled()
        {
            ct.ThrowIfCancellationRequested();
            external.RequireExportScope(identity);
            if(!Enabled(configuration)||(format=="pdf"&&!configuration.GetValue<bool>("ReportExport:Pdf:Enabled")))throw Denied();
        }
        async Task<IndependentSavedLayout> Check(IndependentSavedLayout? expected)
        {
            RequireEnabled();
            await identity.RequireCurrent(owner,IndependentExportAccessOperation.Execute,ct);
            await identity.RequireCurrent(owner,IndependentExportAccessOperation.Download,ct);
            var current=await layouts.Open(report,inputs,ct);
            if(current==null||current.ReportGuid!=report||current.RevisionGuid!=revision||
                current.Document.Pivots?.Count(p=>p.DatasetGuid==dataset)!=1||
                expected!=null&&JsonSerializer.Serialize(current,Json)!=JsonSerializer.Serialize(expected,Json))throw Denied();
            if(format=="pdf")await fonts.RequireReportFontAccess(current.Document.PrintSettings?.Font,ct);
            await identity.RequireCurrent(owner,IndependentExportAccessOperation.Execute,ct);
            await identity.RequireCurrent(owner,IndependentExportAccessOperation.Download,ct);
            RequireEnabled();
            return current;
        }
        var baseline=await Check(null);
        var saved=await runtime.PreviewSavedPivot(report,revision,dataset,inputs,ct);
        if(saved.ReportGuid!=report||saved.RevisionGuid!=revision||saved.Result.DatasetGuid!=dataset)throw Denied();
        await Check(baseline);
        byte[] bytes;
        string mime;
        switch(format)
        {
            case "csv":bytes=IndependentPivotCsv.Render(saved,ct);mime="text/csv; charset=utf-8";break;
            case "xlsx":bytes=IndependentPivotExcel.Render(saved,ct);mime="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet";break;
            case "pdf":bytes=await fonts.RenderAsync(IndependentPivotPdf.Build(saved,baseline.Document.PrintSettings,ct),ct);
                mime="application/pdf";break;
            default:throw Denied();
        }
        // Never publish partial, stale or oversized artifacts.
        if(bytes.Length==0||bytes.Length>24_000_000||
            format=="pdf"&&(bytes.Length<5||!bytes.AsSpan(0,5).SequenceEqual("%PDF-"u8)))throw Denied();
        await Check(baseline);
        ct.ThrowIfCancellationRequested();
        return new(report,revision,dataset,format,mime,"pivot-"+report.ToString("N")+"."+format,bytes);
    }
}
