namespace Domain.Entities;

// Standalone report design, not a physical Table-backed Report.
public sealed class QueryReportDesign : BaseEntity
{
    public Guid RevisionGuid { get; set; }
    public string Name { get; set; } = "";
    public string SchemaJson { get; set; } = "";
    public string SelectedOrdinalsJson { get; set; } = "";
    public CustomQueryRevision Revision { get; set; } = null!;
}
