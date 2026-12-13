namespace Domain.Entities;

// Immutable opt-in parameter definitions. Actual runtime values are not stored.
public sealed class ReportParameterProfile : BaseEntity
{
    public string Name { get; set; } = "";
    public Guid OwnerRoleGuid { get; set; }
    public Guid OrganizationGuid { get; set; }
    public Guid? QueryDesignGuid { get; set; }
    public Guid? ComposedDesignGuid { get; set; }
    public string DocumentJson { get; set; } = "";
}
