using Domain.Attributes;

namespace Domain.Entities;

[ClassName("دیتابیس")]
public class SqlDatabase:AuditedEntity
{
    [PropConfig("عنوان فارسی")] public string FaName { get; set; }
    [PropConfig("عنوان اصلی")] public string EnName { get; set; }
    public virtual ICollection<Table> Tables { get; set; } = new List<Table>();
}