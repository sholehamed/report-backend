namespace Domain.Entities;

// Separate authoring document. No runtime values or result rows.
public sealed class IndependentReportLayout : BaseEntity
{
    public Guid ReportDesignGuid { get; set; }
    public Guid RevisionGuid { get; set; }
    public string SourceStamp { get; set; } = "";
    public string DocumentJson { get; set; } = "";
}
