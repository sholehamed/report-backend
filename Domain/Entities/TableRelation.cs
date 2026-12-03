using Domain.Attributes;

namespace Domain.Entities;

[ClassName("جدول")]
public class TableRelation:AuditedEntity
{
    [PropConfig("جدول مبدا")] public Guid SrcTableGUID { get; set; }
    [PropConfig("جدول پدر")] public Guid DestTableGUID { get; set; }
    
    [PropConfig("عنوان ستون مبدا")] public string SrcKey { get; set; }
    
    [PropConfig("عنوان ستون مقصد")] public string DestKey { get; set; }
    public string? JoinConditionsJson { get; set; }
    public virtual Table SrcTable { get; set; } = null!;
    public virtual Table DestTable { get; set; } = null!;
}