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
        if(host.StartsWith('[')&&host.EndsWith(']'))host=host[1..^1];
        if(host.Length is <1 or >253 || host.Any(char.IsWhiteSpace)||
            Uri.CheckHostName(host) is not (UriHostNameType.Dns or UriHostNameType.IPv4 or UriHostNameType.IPv6))throw Unavailable();
        return host.ToLowerInvariant();
    }

    // Extract the host for the existing operator allowlist, without rewriting the
    // address that SqlClient receives. Protocol/instance/port are authored by the admin.
    private static string AddressHost(string source)
    {
        if(source.Length is <1 or >253||source.Any(char.IsControl)||source.Any(char.IsWhiteSpace)||source.Contains(';'))throw Unavailable();
        var address=source;
        foreach(var prefix in new[]{"tcp:","np:","lpc:"})
            if(address.StartsWith(prefix,StringComparison.OrdinalIgnoreCase)){address=address[prefix.Length..];break;}
        if(address.StartsWith(@"\\"))
        {
            var pipe=address[2..].Split('\\');
            if(!source.StartsWith("np:",StringComparison.OrdinalIgnoreCase)||pipe.Length<3||
                !pipe[1].Equals("pipe",StringComparison.OrdinalIgnoreCase)||pipe.Skip(2).Any(x=>x.Length==0||x is "." or ".."||x.Contains(',')))throw Unavailable();
            return CanonicalHost(pipe[0]);
        }
        var endpoint=address.Split(',');
        if(endpoint.Length>2||endpoint.Length==2&&(!int.TryParse(endpoint[1],out var port)||port is <1 or >65535||!endpoint[1].All(char.IsAsciiDigit)))throw Unavailable();
        var parts=endpoint[0].Split('\\');
        if(parts.Length>2||parts.Length==2&&(parts[1].Length is <1 or >16||!parts[1].All(ch=>char.IsAsciiLetterOrDigit(ch)||ch=='_')))throw Unavailable();
        return CanonicalHost(parts[0]);
    }

    private static string? MetadataHost(IConfiguration configuration)
    {
        try
        {
            var value=configuration.GetConnectionString("ReportSqlServer");
            return string.IsNullOrWhiteSpace(value)?null:AddressHost(new SqlConnectionStringBuilder(value).DataSource);
        }
        catch{return null;}
    }

    internal string ValidateHost(string? value)
    {
        var server=value?.Trim()??"";
        var host=AddressHost(server);
        var explicitHosts=configuration.GetSection(Prefix+"AllowedHosts").GetChildren().Select(c=>c.Value)
            .Where(s=>!string.IsNullOrWhiteSpace(s)).Select(CanonicalHost).ToArray();
        if(explicitHosts.Length==0?host!=MetadataHost(configuration):!explicitHosts.Contains(host,StringComparer.OrdinalIgnoreCase))
            throw new ServiceExeption("سرور اتصال اختصاصی در فهرست مجاز نیست.");
        return server;
    }

    // Older v1 credentials are bound to separate host/port values and used a TCP
    // prefix. Preserve those existing connections until saved in the new format.
    internal static string DataSource(CatalogQueryConnection row)
        =>row.ProtectedPassword.StartsWith("v1:",StringComparison.Ordinal)&&
          !(row.Server is "." or "(local)")&&!row.Server.Contains('\\')
            ?$"tcp:{row.Server},{row.Port}":row.Server;

    internal string InputAddress(string? source,int? port)
    {
        var address=source?.Trim()??"";
        if(port.HasValue)
        {
            if(port.Value is <1 or >65535)throw Unavailable();
            // Compatibility for clients that explicitly send a separate port.
            // Never prepend a protocol or a default port to a new address.
            if(!address.Contains(',')&&!address.Contains('\\')&&address is not ("." or "(local)"))
                address+=","+port.Value;
        }
        return ValidateHost(address);
    }

    internal void Validate(CatalogQueryConnection row)
    {
        if(row.CatalogGuid==Guid.Empty||string.IsNullOrWhiteSpace(row.DatabaseName)||row.DatabaseName.Length>256||
            row.Port is <1 or >65535||string.IsNullOrWhiteSpace(row.Username)||row.Username.Length>128||
            row.Username.Any(char.IsControl)||row.TrustServerCertificate&&!TrustAllowed)
            throw Unavailable();
        _=ValidateHost(DataSource(row));
    }

    internal string Build(CatalogQueryConnection row,string password)
    {
        Validate(row);
        if(string.IsNullOrEmpty(password)||password.Length>256)throw Unavailable();
        return new SqlConnectionStringBuilder{
            DataSource=DataSource(row),InitialCatalog=row.DatabaseName,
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

    private static byte[] Binding(CatalogQueryConnection row,bool legacy)=>JsonSerializer.SerializeToUtf8Bytes(legacy
        ?new object[]{row.CatalogGuid,row.DatabaseName,row.Server,row.Port,row.Username,row.TrustServerCertificate}
        :new object[]{"v2",row.CatalogGuid,row.DatabaseName,row.Server,row.Port,row.Username,row.TrustServerCertificate});

    internal string Protect(CatalogQueryConnection row,string password)
    {
        var key=Key();var plain=Encoding.UTF8.GetBytes(password);
        try
        {
            var nonce=RandomNumberGenerator.GetBytes(12);
            var tag=new byte[16];var cipher=new byte[plain.Length];
            using var aes=new AesGcm(key,tag.Length);
            aes.Encrypt(nonce,plain,cipher,tag,Binding(row,false));
            return "v2:"+Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
        }
        finally{CryptographicOperations.ZeroMemory(key);CryptographicOperations.ZeroMemory(plain);}
    }

    internal string Unprotect(CatalogQueryConnection row)
    {
        var key=Key();byte[]? plain=null;
        try
        {
            var legacy=row.ProtectedPassword.StartsWith("v1:",StringComparison.Ordinal);
            if(!legacy&&!row.ProtectedPassword.StartsWith("v2:",StringComparison.Ordinal)||row.ProtectedPassword.Length>2048)
                throw Unavailable();
            var bytes=Convert.FromBase64String(row.ProtectedPassword[3..]);
            if(bytes.Length<=28)throw Unavailable();
            plain=new byte[bytes.Length-28];
            using var aes=new AesGcm(key,16);
            aes.Decrypt(bytes.AsSpan(0,12),bytes.AsSpan(28),bytes.AsSpan(12,16),plain,Binding(row,legacy));
            return Encoding.UTF8.GetString(plain);
        }
        catch(FormatException){throw Unavailable();}
        catch(CryptographicException){throw Unavailable();}
        finally{CryptographicOperations.ZeroMemory(key);if(plain!=null)CryptographicOperations.ZeroMemory(plain);}
    }
}
