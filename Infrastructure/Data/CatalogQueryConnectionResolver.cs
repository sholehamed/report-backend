using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;

namespace Infrastructure.Data;

// Only the trusted query verifier and admin service may resolve these secrets.
// No connection strings/passwords/ciphertexts are returned to HTTP clients.
public sealed class CatalogQueryConnectionResolver(IApplicationDbContext db,IConfiguration configuration,IHostEnvironment environment)
{
    internal const string Prefix="Report:CatalogConnections:";
    internal static ServiceExeption Unavailable()=>new("اتصال اختصاصی کاتالوگ معتبر نیست.");
    public static bool Enabled(IConfiguration configuration)=>configuration.GetValue<bool>(Prefix+"Enabled");
    internal bool TrustAllowed=>environment.IsDevelopment();
    internal static string? Legacy(IConfiguration configuration,Guid catalog)
        =>configuration[$"Report:CustomQueryConnections:{catalog:D}:ConnectionString"];

    internal async Task<CatalogQueryConnection?> Stored(Guid catalog,CancellationToken ct,bool tracking=false)
    {
        var query=tracking?db.CatalogQueryConnection:db.CatalogQueryConnection.AsNoTracking();
        return await query.SingleOrDefaultAsync(x=>x.CatalogGuid==catalog,ct);
    }

    public async Task<string?> Resolve(Guid catalog,string database,CancellationToken ct)
    {
        // Old databases and installations never query the new table if disabled.
        if(!Enabled(configuration))return Legacy(configuration,catalog);
        var row=await Stored(catalog,ct);
        if(row==null)return Legacy(configuration,catalog);
        // Never fall back to another credential when an explicit stored entry is invalid.
        if(row.DatabaseName!=database)throw Unavailable();
        return Build(row,Unprotect(row));
    }

    private static string CanonicalHost(string? input)
    {
        var host=input?.Trim()??"";
        if(host=="."||host.Equals("(local)",StringComparison.OrdinalIgnoreCase))host="localhost";
        if(host.Length is <1 or >253 || host.Any(ch=>char.IsWhiteSpace(ch)) ||
            Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4))throw Unavailable();
        return host.ToLowerInvariant();
    }

    private static string? MetadataHost(IConfiguration configuration)
    {
        try
        {
            var value=configuration.GetConnectionString("ReportSqlServer");
            if(string.IsNullOrWhiteSpace(value))return null;
            var server=new SqlConnectionStringBuilder(value).DataSource;
            if(server.StartsWith("tcp:",StringComparison.OrdinalIgnoreCase))server=server[4..];
            return CanonicalHost(server.Split(',', (char)92)[0]);
        }
        catch{return null;}
    }

    internal string ValidateHost(string? value)
    {
        // Validate the host separately from the instance name. Retain the local alias:
        // replacing '.' with 'tcp:localhost,1433' breaks default/named local instances.
        var server=value?.Trim()??"";
        if(server.Length>253||server.Any(char.IsWhiteSpace))throw Unavailable();
        var parts=server.Split('\\');
        if(parts.Length>2||parts.Length==2&&(parts[1].Length is <1 or >16||
            !parts[1].All(ch=>char.IsAsciiLetterOrDigit(ch)||ch=='_')))throw Unavailable();
        var host=CanonicalHost(parts[0]);
        var explicitHosts=configuration.GetSection(Prefix+"AllowedHosts").GetChildren().Select(c=>c.Value)
            .Where(s=>!string.IsNullOrWhiteSpace(s)).Select(CanonicalHost).ToArray();
        // Empty allowlist means the existing SQL metadata host only. Other
        // servers require a deliberate operator allowlist, not a per-catalog secret.
        if(explicitHosts.Length==0?host!=MetadataHost(configuration):!explicitHosts.Contains(host,StringComparer.OrdinalIgnoreCase))
            throw new ServiceExeption("سرور اتصال اختصاصی در فهرست مجاز نیست.");
        return server.ToLowerInvariant();
    }

    private static bool UsesInstanceAddress(string server)=>(server is "." or "(local)")||server.Contains('\\');

    internal void Validate(CatalogQueryConnection row)
    {
        if(row.CatalogGuid==Guid.Empty||string.IsNullOrWhiteSpace(row.DatabaseName)||row.DatabaseName.Length>256||
            row.Port is <1 or >65535||string.IsNullOrWhiteSpace(row.Username)||row.Username.Length>128||
            row.Username.Any(char.IsControl)||row.TrustServerCertificate&&!TrustAllowed)
            throw Unavailable();
        row.Server=ValidateHost(row.Server);
        // The persisted schema requires a port. For instance addresses 1433 is
        // only a compatibility placeholder; SqlClient resolves the instance.
        if(UsesInstanceAddress(row.Server)&&row.Port!=1433)throw Unavailable();
    }

    internal string Build(CatalogQueryConnection row,string password)
    {
        Validate(row);
        if(string.IsNullOrEmpty(password)||password.Length>256)throw Unavailable();
        return new SqlConnectionStringBuilder{
            DataSource=UsesInstanceAddress(row.Server)?row.Server:$"tcp:{row.Server},{row.Port}",InitialCatalog=row.DatabaseName,
            UserID=row.Username,Password=password,Encrypt=SqlConnectionEncryptOption.Mandatory,TrustServerCertificate=row.TrustServerCertificate,
            PersistSecurityInfo=false,ApplicationIntent=ApplicationIntent.ReadOnly,Pooling=false
        }.ConnectionString;
    }

    private byte[] Key()
    {
        try
        {
            var key=Convert.FromBase64String(configuration[Prefix+"EncryptionKey"]??"");
            if(key.Length==32)return key;
            CryptographicOperations.ZeroMemory(key);
        }
        catch(FormatException){}
        throw new ServiceExeption("کلید رمزنگاری اتصال کاتالوگ تنظیم نشده یا معتبر نیست.");
    }

    private static byte[] Binding(CatalogQueryConnection row)=>JsonSerializer.SerializeToUtf8Bytes(
        new object[]{row.CatalogGuid,row.DatabaseName,row.Server,row.Port,row.Username,row.TrustServerCertificate});

    internal string Protect(CatalogQueryConnection row,string password)
    {
        var key=Key();var plain=Encoding.UTF8.GetBytes(password);
        try
        {
            var nonce=RandomNumberGenerator.GetBytes(12);
            var tag=new byte[16];var cipher=new byte[plain.Length];
            using var aes=new AesGcm(key,tag.Length);
            aes.Encrypt(nonce,plain,cipher,tag,Binding(row));
            return "v1:"+Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
        }
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);}
    }

    internal string Unprotect(CatalogQueryConnection row)
    {
        var key=Key();byte[]? plain=null;
        try
        {
            if(!row.ProtectedPassword.StartsWith("v1:",StringComparison.Ordinal)||row.ProtectedPassword.Length>2048)
                throw Unavailable();
            var bytes=Convert.FromBase64String(row.ProtectedPassword[3..]);
            if(bytes.Length<=28)throw Unavailable();
            plain=new byte[bytes.Length-28];
            using var aes=new AesGcm(key,16);
            aes.Decrypt(bytes.AsSpan(0,12),bytes.AsSpan(28),bytes.AsSpan(12,16),plain,Binding(row));
            return Encoding.UTF8.GetString(plain);
        }
        catch(FormatException){throw Unavailable();}
        catch(CryptographicException){throw Unavailable();}
        finally{CryptographicOperations.ZeroMemory(key);if(plain!=null)CryptographicOperations.ZeroMemory(plain);}
    }
}
