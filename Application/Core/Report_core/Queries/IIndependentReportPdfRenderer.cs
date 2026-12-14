namespace Application.Core.Report_core.Queries;

// Only server-owned, already authorized presentation documents are accepted.
// The output remains internal until the export job/API authorizes publication.
public interface IIndependentReportPdfRenderer
{
    Task<byte[]> RenderAsync(IndependentPdfDocument document,CancellationToken ct=default);
    Task<byte[]> RenderWithFontAsync(IndependentPdfDocument document,IndependentPrintFont font,CancellationToken ct=default);
}
