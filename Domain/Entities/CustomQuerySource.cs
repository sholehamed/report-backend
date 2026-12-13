namespace Domain.Entities;

// Storage identity only. Not a Table and not an executable data source.
public sealed class CustomQuerySource : BaseEntity
{
    public Guid CatalogGuid { get; set; }
    public Guid OrganizationGuid { get; set; }
    public Guid OwnerRoleGuid { get; set; }
    public int CurrentVersion { get; set; }
    public SqlDatabase Catalog { get; set; } = null!;
    public ICollection<CustomQueryRevision> Revisions { get; set; } = new List<CustomQueryRevision>();
}
