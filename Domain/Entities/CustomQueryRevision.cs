namespace Domain.Entities;

// A new immutable snapshot is appended for each accepted draft change.
public sealed class CustomQueryRevision : BaseEntity
{
    public Guid QueryGuid { get; set; }
    public int Version { get; set; }
    public Guid AuthorRoleGuid { get; set; }
    public string DraftJson { get; set; } = "";
    public CustomQuerySource Query { get; set; } = null!;
}
