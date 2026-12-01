
using Domain.Attributes;
using System.ComponentModel.DataAnnotations.Schema;

namespace Domain.Entities;

[ClassName("دسته بندی گزارش",columnName:nameof(Title))]
public partial class ReportCategory:PrivateAuditedEntity
{
    [PropConfig("دسته بندی والد",relation:nameof(ReportCategory))]
    public Guid? ParentGuid { get; set; }
    [PropConfig("عنوان")]
    public string Title { get; set; }
    [PropConfig("ترتیب")]
    public int? SortOrder { get; set; }

    public virtual ICollection<ReportCategory> InverseParent { get; set; } = new List<ReportCategory>();
    [ForeignKey(nameof(ParentGuid))]
    public virtual ReportCategory Parent { get; set; }
    public virtual ICollection<Table>? Tables { get; set; }
}