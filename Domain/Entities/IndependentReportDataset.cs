namespace Domain.Entities;

// Relational reference index for the immutable container identity, checked on reopen.
public sealed class IndependentReportDataset : BaseEntity
{
    public Guid ReportDesignGuid { get; set; }
    public Guid DatasetGuid { get; set; }
    public int Position { get; set; }
    public Guid? QueryDesignGuid { get; set; }
    public Guid? ComposedDesignGuid { get; set; }
}
