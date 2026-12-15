namespace Domain.Entities;

// Internal job metadata, deliberately independent of request/audit interceptors.
// UTC ticks are explicit and portable across metadata database providers.
public sealed class IndependentExportJobRow
{
    public Guid GUID {get;set;}
    public Guid UserGuid {get;set;}
    public Guid RoleGuid {get;set;}
    public Guid OrganizationGuid {get;set;}
    public Guid ReportGuid {get;set;}
    public Guid? RevisionGuid {get;set;}
    public string DefinitionStamp {get;set;}="";
    public string Format {get;set;}="";
    public Guid IdempotencyKey {get;set;}
    public string InputsJson {get;set;}="";
    public string Fingerprint {get;set;}="";
    public string Status {get;set;}="";
    public long Revision {get;set;}
    public int Attempts {get;set;}
    public Guid? Lease {get;set;}
    public long? LeaseUntilUtcTicks {get;set;}
    public long CreatedUtcTicks {get;set;}
    public long UpdatedUtcTicks {get;set;}
    public long? ArtifactLength {get;set;}
    public string? ArtifactSha256 {get;set;}
}
