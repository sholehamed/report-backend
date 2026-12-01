using Domain.Attributes;

namespace Domain.Entities;

[ClassName("گزارش")]
public class Report:BaseEntity
{
    [PropConfig("عنوان")]  public string Name { get; set; }
    [PropConfig("جدول اصلی")]  public Guid TargetTableGUID { get; set; }
    
    public virtual ICollection<ReportTable> ReportTables { get; set; } = new List<ReportTable>();
    public virtual Table TargetTable { get; set; } = null!;
}