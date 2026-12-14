namespace Domain.Entities;

// Immutable author-scoped container. Runtime samples and result rows are never persisted.
public sealed class IndependentReportDesign : BaseEntity
{
    public string Name { get; set; } = "";
    public Guid OwnerRoleGuid { get; set; }
    public Guid OrganizationGuid { get; set; }
    public Guid CatalogGuid { get; set; }
    public string IdentityJson { get; set; } = "";
    public string ParameterJson { get; set; } = "";
    public string SchemaJson { get; set; } = "";
}
