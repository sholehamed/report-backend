namespace Application.Core.Report_core.Queries;

// Server-side renderer input, never a request DTO or public full-row JSON endpoint.
// Columns and rows are in the saved layout's leaf order (or verified schema order).
public sealed record IndependentExportDataset(Guid DatasetGuid,string Label,
    IReadOnlyList<CustomQueryVerifiedColumn> Columns,IReadOnlyList<IReadOnlyList<string?>> Rows,
    IndependentRenderedTable? Table,int PreviewSampleRowCount)
{
    public bool Calculated{get;init;}
    public IReadOnlyList<IndependentExpressionToneRule>? ToneRules{get;init;}
}

public sealed record IndependentExportSnapshot(Guid ReportGuid,string Name,Guid? RevisionGuid,
    IReadOnlyList<IndependentExportDataset> Datasets)
{
    public IndependentPrintSettings? PrintSettings {get;init;}
}
