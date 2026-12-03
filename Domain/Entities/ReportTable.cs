using Domain.Attributes;

namespace Domain.Entities;

[ClassName("جدول استفاده شده در گزارش")]
public class ReportTable:BaseEntity
{
    [PropConfig("گزارش")]  public Guid ReportGUID { get; set; }
    [PropConfig("ستون در جدول فرزند")]  public string ChildColumnName { get; set; }
    [PropConfig("ستون در جدول پدر")]  public string ParentColumnName { get; set; }
    [PropConfig("نام جدول فرزند در کوری")]  public string ChildTableAlias { get; set; }
    [PropConfig("نام جدول پدر در کوری")]  public string ParentTableAlias { get; set; }
    [PropConfig("Level")]  public int Level { get; set; }
    [PropConfig("گزارش")]  public Guid? TableRelationGUID { get; set; }
    [PropConfig("جدول فرزند")]  public Guid? ChildTableGUID { get; set; }
    [PropConfig("جدول پدر")]  public Guid? ParentTableGUID { get; set; }
    
    [PropConfig("PathIdentifier")]  public int? PathIdentifier { get; set; }
    public string? JoinConditionsJson { get; set; }
    public virtual Table ChildTable { get; set; } = null!;
    public virtual Report Report { get; set; } = null!;
    public virtual Table ParentTable { get; set; } = null!;
    public virtual TableRelation TableRelation { get; set; } = null!;
}