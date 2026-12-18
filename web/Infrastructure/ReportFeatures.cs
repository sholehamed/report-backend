namespace web.Infrastructure;

// Product functionality ships enabled. The service-level checks remain as
// defense in depth and for isolated test hosts; no developer/user feature
// activation is required at the actual application composition root.
public static class ReportFeatures
{
    private static readonly string[] EnabledKeys =
    [
        "Report:CatalogConnections:Enabled",
        "Report:EnableCustomQueryDrafts",
        "Report:EnableCustomQueryMetadata",
        "Report:EnableCustomQueryPreview",
        "Report:EnableQueryReportDesigns",
        "Report:EnableComposedQueryPreview",
        "Report:EnableComposedReportDesigns",
        "Report:EnableReportParameterProfiles",
        "Report:EnableParameterTableLookups",
        "Report:EnableParameterViewLookups",
        "Report:EnableParameterFkSuggestions",
        "Report:EnableParameterCascades",
        "Report:EnableParameterQueryLookups",
        "Report:EnableParameterQueryInputBindings",
        "Report:EnableIndependentDatasetDesigns",
        "Report:EnableIndependentDatasetLookups",
        "Report:EnableIndependentTableLayouts",
        "Report:EnableTableFooterDatasetTotals",
        "Report:EnableIndependentPivotPreview",
        "Report:EnableIndependentLayoutExpressions",
        "Report:EnableIndependentVisualLayout",
        "Report:EnableIndependentPrintSettings",
        "Report:EnableIndependentPrintPdfPreview",
        "Report:EnableIndependentLayoutExport",
        "Report:EnableIndependentStreaming",
        "ReportExport:Pdf:Enabled",
        "ReportExport:Fonts:EnableCustomAuthoring",
        "ReportExport:Fonts:EnableCustomReportFonts",
        "ReportExport:Fonts:EnableManagementHttp",
        "ReportExport:Fonts:Storage:Enabled",
        "ReportExport:Fonts:Sanitizer:Enabled",
        "ReportExport:Pivot:Enabled",
        "ReportExport:Pivot:Http:Enabled",
        "ReportExport:Jobs:Enabled",
        "ReportExport:Jobs:Admission:Enabled",
        "ReportExport:Jobs:Http:Enabled",
        "ReportExport:Jobs:Management:Enabled",
        "ReportExport:Jobs:Renderer:Enabled",
        "ReportExport:Jobs:Storage:Enabled",
        "ReportExport:Jobs:Worker:Enabled",
        "ReportExport:Jobs:Maintenance:Enabled",
        "ReportExport:Jobs:Spool:Enabled",
        "ReportExport:Jobs:Spool:Sort:Enabled",
        "ReportExport:Jobs:StreamingCsv:Enabled",
        "ReportExport:Jobs:StreamingExcel:Enabled",
        "ReportExport:Jobs:StreamingPdf:Enabled",
        "ReportExport:Jobs:StreamingPdf:AssemblyEnabled"
    ];

    public static void EnableAll(IConfiguration configuration)
    {
        foreach(var key in EnabledKeys) configuration[key]="true";
        // Never activate local/demo Identity or grant roles. Native uploads
        // still require an operator-provisioned isolation launcher.
        configuration["ReportExport:Fonts:Sanitizer:RequireIsolationLauncher"]="true";
    }
}
