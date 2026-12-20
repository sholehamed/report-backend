using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Internal implementation for a verified non-HTTP operation scope. All report
// services must be constructed in the same dedicated data scope. No registration
// until the company authority and worker-scope factory have been integrated.
public sealed class IndependentExportCurrentAccess(IndependentExportExecutionScope scope,
    Application.Repository.ExternalService external,IndependentReportDesignStore reports,
    IndependentReportLayoutStore layouts,IndependentReportFontPdfService fonts,
    IConfiguration configuration):IIndependentExportAccess
{
    private static void RequirePolicy(IConfiguration configuration,string format)
    {
        if(!configuration.GetValue<bool>("ReportExport:Jobs:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Renderer:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Storage:Enabled")||
            !configuration.GetValue<bool>("ReportExport:Jobs:Spool:Enabled")||
            !configuration.GetValue<bool>("Report:EnableIndependentStreaming")||
            !configuration.GetValue<bool>("Report:EnableIndependentLayoutExport")||
            !configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
            !configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))
            throw IndependentExportJobRequest.Denied();
        var enabled=format switch
        {
            "csv"=>configuration.GetValue<bool>("ReportExport:Jobs:StreamingCsv:Enabled"),
            "xlsx"=>configuration.GetValue<bool>("ReportExport:Jobs:StreamingExcel:Enabled"),
            "pdf"=>configuration.GetValue<bool>("ReportExport:Pdf:Enabled")&&
                configuration.GetValue<bool>("ReportExport:Jobs:StreamingPdf:Enabled")&&
                configuration.GetValue<bool>("ReportExport:Jobs:StreamingPdf:AssemblyEnabled"),
            _=>false
        };
        if(!enabled)throw IndependentExportJobRequest.Denied();
    }

    public Task RequireCurrent(IndependentExportJobRequest request,IndependentExportAccessOperation operation,
        CancellationToken ct=default)
        =>RequireAuthorizedDefinition(request,operation,reports,layouts,fonts,configuration,async token=>{
            external.RequireExportScope(scope);
            await scope.RequireCurrent(request.Owner,operation,token);
            external.RequireExportScope(scope);
        },ct);

    // Share existing definition and format checks without weakening worker identity.
    public static async Task RequireAuthorizedDefinition(IndependentExportJobRequest request,
        IndependentExportAccessOperation operation,IndependentReportDesignStore reports,
        IndependentReportLayoutStore layouts,IndependentReportFontPdfService fonts,
        IConfiguration configuration,Func<CancellationToken,Task> requireScope,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(request==null||!Enum.IsDefined(operation))throw IndependentExportJobRequest.Denied();
        RequirePolicy(configuration,request.Format);
        await requireScope(ct);
        var inputs=request.ReadInputs();
        // Open uses the current authoring scope, source preflight, typed inputs,
        // lookup binding, saved schema and field grants. No report rows returned.
        var report=await reports.Open(request.ReportGuid,inputs,ct);
        var layout=await layouts.Open(request.ReportGuid,inputs,ct);
        if(report.Guid!=request.ReportGuid||layout?.RevisionGuid!=request.RevisionGuid||
            IndependentExportDefinitionStamp.Compute(report,layout)!=request.DefinitionStamp)
            throw IndependentExportJobRequest.Denied();
        var grouped=layout?.Document.Tables.Any(t=>t.Footer?.Scope=="group")==true;
        void RequireGrouping()
        {
            if(grouped&&!configuration.GetValue<bool>("ReportExport:Jobs:Spool:Sort:Enabled"))
                throw IndependentExportJobRequest.Denied();
        }
        void RequireVisual()
        {
            if(layout?.Document.VisualLayout==null||
                !configuration.GetValue<bool>("Report:EnableIndependentVisualLayout"))return;
            IndependentVisualLayoutContract.RequireSources(layout.Document);
            var blocks=layout.Document.VisualLayout.Blocks;
            if(blocks.Any(b=>b.Kind is "pivot" or "pivotChart")&&
                !configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")||
                blocks.Any(b=>b.Kind is "rowExpressions" or "datasetExpressions")&&
                !configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))
                throw IndependentExportJobRequest.Denied();
        }
        RequireGrouping();RequireVisual();
        if(request.Format=="pdf"&&layout?.Document.PrintSettings?.Font is { } reference)
        {
            if(fonts==null)throw IndependentExportJobRequest.Denied();
            await fonts.RequireReportFontAccess(reference,ct);
        }
        // Re-establish membership again after potentially long metadata checks.
        await requireScope(ct);
        RequirePolicy(configuration,request.Format);
        RequireGrouping();RequireVisual();
        ct.ThrowIfCancellationRequested();
    }
}
