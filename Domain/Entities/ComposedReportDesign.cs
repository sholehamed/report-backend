namespace Domain.Entities;

// Immutable composition definition; runtime parameter values are never stored here.
public sealed class ComposedReportDesign : BaseEntity
{
    public string Name { get; set; } = "";
    public Guid OwnerRoleGuid { get; set; }
    public Guid OrganizationGuid { get; set; }
    public Guid? LeftTableGuid { get; set; }
    public Guid? RightTableGuid { get; set; }
    public Guid? LeftRevisionGuid { get; set; }
    public Guid? RightRevisionGuid { get; set; }
    public string DefinitionJson { get; set; } = "";
    public string SchemaJson { get; set; } = "";
}
