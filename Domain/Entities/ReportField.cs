using Domain.Attributes;

namespace Domain.Entities;

[ClassName("فیلد های گزارش")]
public class ReportField:BaseEntity
{
    [PropConfig("گزارش")]  public Guid ReportGUID { get; set; }
    
    [PropConfig("گزارش")]  public Guid? ReportTableGUID { get; set; }
    [PropConfig("فیلد")]  public Guid FieldGUID { get; set; }
    [PropConfig("ترتیب نمایش")]  public int Gorder { get; set; }
    [PropConfig("نمایش در گزارش")]  public bool IsActive { get; set; }
    
    public virtual Report Report { get; set; } = null!;
    public virtual ReportTable ReportTable { get; set; } = null!;
    public virtual Field Field { get; set; } = null!;
}