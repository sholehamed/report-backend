using Domain.Attributes;

namespace Domain.Entities;

[ClassName("گزارش")]
public class Report:BaseEntity
{
    [PropConfig("عنوان")]  public string Name { get; set; }
    [PropConfig("جدول اصلی")]  public Guid TargetTableGUID { get; set; }
    
    // Null means legacy ReportField output selection; an empty JSON array is an explicit empty output.
    public string? OutputColumnsJson { get; set; }
    public string? ChartsJson { get; set; }
    public string? FilterDesignJson { get; set; }
    public string? DesignerSettingsJson { get; set; }
    public virtual ICollection<ReportTable> ReportTables { get; set; } = new List<ReportTable>();
    public virtual Table TargetTable { get; set; } = null!;
}