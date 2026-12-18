namespace Domain.Entities;

// Private, one-to-one connection metadata. Never projected into catalog DTOs.
public sealed class CatalogQueryConnection
{
    public Guid CatalogGuid { get; set; }
    public string DatabaseName { get; set; } = "";
    public string Server { get; set; } = "";
    public int Port { get; set; }
    public string Username { get; set; } = "";
    public string ProtectedPassword { get; set; } = "";
    public bool TrustServerCertificate { get; set; }
    public Guid Version { get; set; }
    public Guid UpdatedBy { get; set; }
    public DateTime UpdatedUtc { get; set; }
}
