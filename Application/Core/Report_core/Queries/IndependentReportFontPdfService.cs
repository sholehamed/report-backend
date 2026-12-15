namespace Application.Core.Report_core.Queries;

// Internal orchestration only. The caller must authorize the report data before
// calling this service. Custom lookup rechecks current author scope, not a
// client-provided organization. Worker-specific scope is a future job concern.
public sealed class IndependentReportFontPdfService(IIndependentPrintFontRegistry builtIn,
    CustomPrintFontService custom,IIndependentReportPdfRenderer renderer)
{
    public async Task<IndependentPrintFont> ResolveAsync(PrintFontReference reference,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(reference==null)throw CustomPrintFontContract.Denied();
        IndependentPrintFontRegistryContract.Reference(reference.FamilyId,reference.VersionId);
        if(reference.FamilyId.StartsWith("custom-",StringComparison.Ordinal))
            return IndependentPrintFont.FromCustom(await custom.Resolve(reference,ct));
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
        return await renderer.RenderWithFontAsync(document,font,ct);
    }
}
