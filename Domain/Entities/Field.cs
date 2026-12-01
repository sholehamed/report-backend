using Domain.Attributes;

namespace Domain.Entities;

[ClassName("فیلد")]
public class Field:AuditedEntity
{
    [PropConfig("جدول")] public Guid TableGUID { get; set; }
    [PropConfig("عنوان فارسی")] public string Name { get; set; }
    [PropConfig("عنوان اصلی")] public string EnName { get; set; }
    [PropConfig("نوع فیلد")] public string FieldType { get; set; }
    
    public virtual Table Table { get; set; } = null!;
}