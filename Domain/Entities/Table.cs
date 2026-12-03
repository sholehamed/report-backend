using System.ComponentModel.DataAnnotations.Schema;
using Domain.Attributes;
using Microsoft.EntityFrameworkCore.Metadata.Internal;

namespace Domain.Entities;

[ClassName("جدول")]
public class Table : AuditedEntity
{
    [PropConfig("دیتا بیس")] public Guid SqlDatabaseGUID { get; set; }
    [PropConfig("عنوان فارسی")] public string Name { get; set; }
    [PropConfig("عنوان اصلی")] public string EnName { get; set; }
    [PropConfig("عنوان کلید")] public string KeyName { get; set; }
    [PropConfig("اسکیما")] public string Schema { get; set; }
    [PropConfig("دسته بندی")]
    public Guid CategoryGUID { get; set; }
    [ForeignKey(nameof(CategoryGUID))]
    public virtual ReportCategory? Category { get; set; }

    public bool? EnableSoftDeleteFilter { get; set; }
    public string? SoftDeleteColumn { get; set; }
    public bool? EnableOrgLocationFilter { get; set; }
    public string? OrgLocationColumn { get; set; }

    public virtual SqlDatabase SqlDatabase { get; set; } = null!;

    public virtual ICollection<Field> Fields { get; set; } = new List<Field>();
    [InverseProperty(nameof(TableRelation.SrcTable))]
    public virtual ICollection<TableRelation> SourceRelations { get; set; } = new List<TableRelation>();

    [InverseProperty(nameof(TableRelation.DestTable))]
    public virtual ICollection<TableRelation> DestinationRelations { get; set; } = new List<TableRelation>();

    public virtual ICollection<Report> Reports { get; set; } = new List<Report>();
}