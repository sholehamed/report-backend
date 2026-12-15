namespace Application.Core.Report_core.Queries;

// Internal orchestration only. The caller must authorize the report data before
// calling this service. Custom lookup rechecks current report-use scope, not a
// client-provided organization. Worker-specific scope is a future job concern.
public sealed class IndependentReportFontPdfService(IIndependentPrintFontRegistry builtIn,
    CustomPrintFontService custom,IIndependentReportPdfRenderer renderer)
{
    private CustomPrintFontService RequireCustom()=>custom??throw CustomPrintFontContract.Denied();

    public async Task<IReadOnlyList<PrintFontDescriptor>> ListForReport(CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        var bundled=builtIn.List();
        var additional=await RequireCustom().ListForReport(ct);
        ct.ThrowIfCancellationRequested();
        return bundled.Concat(additional).ToArray();
    }

    public Task RequireReportFontAccess(PrintFontReference? reference,CancellationToken ct=default)
        =>reference?.FamilyId.StartsWith("custom-",StringComparison.Ordinal)==true
            ?RequireCustom().AuthorizeReportUse(ct):Task.CompletedTask;

    public async Task<IndependentPrintFont> ResolveAsync(PrintFontReference reference,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(reference==null)throw CustomPrintFontContract.Denied();
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        if(reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal))
            return IndependentPrintFont.FromCustom(await RequireCustom().ResolveForReport(reference,ct));
        var selected=builtIn.Resolve(reference);
        IndependentPrintFontRegistryContract.RequireMatch(reference,selected);
        ct.ThrowIfCancellationRequested();
        return selected.Font;
    }

    public Task<byte[]> RenderAsync(IndependentPdfDocument document,CancellationToken ct=default)
    {
        var settings=IndependentPrintSettingsContract.Resolve(document.PrintSettings);
        return settings.Settings.Font is { } reference?RenderAsync(document,reference,ct):renderer.RenderAsync(document,ct);
    }

    public async Task<byte[]> RenderAsync(IndependentPdfDocument document,PrintFontReference reference,CancellationToken ct=default)
    {
        if(document.PrintSettings?.Font is { } pinned&&pinned!=reference)throw CustomPrintFontContract.Denied();
        _=IndependentPrintSettingsContract.Resolve(document.PrintSettings);
        var font=await ResolveAsync(reference,ct);
        var pdf=await renderer.RenderWithFontAsync(document,font,ct);
        await RequireReportFontAccess(reference,ct);
        ct.ThrowIfCancellationRequested();
        return pdf;
    }
}
