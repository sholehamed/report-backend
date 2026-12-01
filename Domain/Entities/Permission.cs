
using Domain.Attributes;

namespace Domain.Entities;
[ClassName("دسترسی")]
public partial class Permission:PrivateAuditedEntity
{
    [PropConfig("فیلد")]
    public Guid FieldGuid { get; set; }
    public virtual Field? Field  { get; set; }
    [PropConfig("نقش")]
    public Guid? RoleGuid { get; set; }
}