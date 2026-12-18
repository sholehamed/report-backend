using Application.Repository;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;

namespace web.Infrastructure;

/// <summary>Separate, operator-enabled localhost session; never a production Identity provider.</summary>
public sealed class LocalDevelopmentIdentityHost
{
    private const string Origin = "http://localhost:4200";
    private const string TokenPrefix = "report-local-demo:actual:";
    private const string LoginPath = "/Report/LocalIdentity/Login";
    private const string SessionPath = "/Report/LocalIdentity/Session";
    private const string LogoutPath = "/Report/LocalIdentity/Logout";
    private readonly LocalDevelopmentIdentity identity;
    private readonly byte[] passwordHash;
    private readonly Guid membership = Guid.NewGuid();
    private readonly object sync = new();
    private Session? session;
    private sealed record Session(string Token, DateTimeOffset Expires);
    private sealed record Credentials(string? Username, string? Password);

    private LocalDevelopmentIdentityHost(LocalDevelopmentIdentity identity, string password)
    {
        this.identity = identity;
        passwordHash = SHA256.HashData(Encoding.UTF8.GetBytes(password));
    }

    public static LocalDevelopmentIdentityHost? Configure(IConfiguration config, IHostEnvironment environment,
        string? httpAddress, string? grpcAddress)
    {
        if (!LocalDevelopmentIdentity.Enabled(config)) return null;
        if (!environment.IsDevelopment())
            throw new InvalidOperationException("Report local Identity is available only in Development.");
        if (!string.Equals(httpAddress,"http://127.0.0.1:1006",StringComparison.OrdinalIgnoreCase) ||
            !Uri.TryCreate(grpcAddress,UriKind.Absolute,out var grpc) || grpc.Scheme!="http" ||
            grpc.Host!="127.0.0.1" || grpc.Port<=0 || grpc.AbsolutePath!="/" ||
            !string.IsNullOrEmpty(grpc.UserInfo) || !string.IsNullOrEmpty(grpc.Query) || !string.IsNullOrEmpty(grpc.Fragment))
            throw new InvalidOperationException("Local Identity requires Report_URL=http://127.0.0.1:1006 and a loopback Report_GRPCUrl.");
        Guid RequiredGuid(string name) =>
            Guid.TryParse(config["Report:LocalIdentity:"+name],out var value) && value!=Guid.Empty
            ? value : throw new InvalidOperationException("A real nonempty Report:LocalIdentity:"+name+" is required.");
        var password=config["Report:LocalIdentity:Password"];
        if(string.IsNullOrWhiteSpace(password)||password.Length<16||password.Length>256)
            throw new InvalidOperationException("Set a private local Identity password of 16–256 characters.");
        var actor=new LocalDevelopmentIdentity(RequiredGuid("UserGuid"),RequiredGuid("RoleGuid"),RequiredGuid("OrgLocationGuid"));
        // No real Identity server/key is needed for this isolated listener. Only
        // sessions from this middleware are accepted; never accept a company JWT here.
        config["ValidIssuer"]="report-local-development";
        config["ValidAudience"]="report-local-development";
        config["IssuerSigningKey"]=Convert.ToHexString(RandomNumberGenerator.GetBytes(32));
        // Preview/design features are available in this explicit local mode, but
        // honor any existing explicit off switch and never grant data fields.
        foreach(var feature in new[]{
            "EnableCustomQueryDrafts","EnableCustomQueryMetadata","EnableCustomQueryPreview",
            "EnableQueryReportDesigns","EnableComposedQueryPreview","EnableComposedReportDesigns",
            "EnableReportParameterProfiles","EnableParameterTableLookups","EnableParameterViewLookups",
            "EnableParameterFkSuggestions","EnableParameterCascades","EnableParameterQueryLookups","EnableParameterQueryInputBindings",
            "EnableIndependentDatasetDesigns","EnableIndependentDatasetLookups","EnableIndependentTableLayouts",
            "EnableTableFooterDatasetTotals","EnableIndependentPivotPreview","EnableIndependentLayoutExpressions","EnableIndependentVisualLayout"})
            if(config["Report:"+feature]==null) config["Report:"+feature]="true";
        // An explicitly configured allowlist wins. Existing field grants and
        // organization predicates still apply to every query and saved report.
        if(!config.GetSection("Report:CustomQueryAuthorRoles").GetChildren().Any() &&
            config["Report:CustomQueryAuthorRoles"]==null)
            config["Report:CustomQueryAuthorRoles:0"]=actor.RoleGuid.ToString();
        return new LocalDevelopmentIdentityHost(actor,password);
    }

    public async Task InvokeAsync(HttpContext context, RequestDelegate next)
    {
        var request=context.Request;
        // Development must be direct browser-to-loopback, not a proxied/Gateway deployment.
        if (!LocalDevelopmentIdentity.IsLoopback(context) ||
            request.Host.Host!="127.0.0.1" || request.Host.Port!=1006 ||
            request.Headers.Origin.Count!=1 || request.Headers.Origin.ToString()!=Origin ||
            request.Headers.Keys.Any(h=>h.Equals("Forwarded",StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("X-Forwarded-",StringComparison.OrdinalIgnoreCase) ||
                h.StartsWith("X-Original-",StringComparison.OrdinalIgnoreCase)) ||
            !request.Path.StartsWithSegments("/Report"))
        {
            context.Response.StatusCode=403;
            return;
        }
        context.Response.Headers.CacheControl="no-store";
        if (request.Path==LoginPath && HttpMethods.IsPost(request.Method))
        {
            if (request.ContentLength is >4096) { context.Response.StatusCode=413; return; }
            Credentials? credentials;
            try { credentials=await request.ReadFromJsonAsync<Credentials>(context.RequestAborted); }
            catch (Exception ex) when (ex is JsonException or InvalidOperationException or BadHttpRequestException)
            { context.Response.StatusCode=400; return; }
            var password=credentials?.Password;
            if(credentials?.Username!="local-admin" || password==null || password.Length<16 || password.Length>256 ||
               !CryptographicOperations.FixedTimeEquals(passwordHash,SHA256.HashData(Encoding.UTF8.GetBytes(password))))
            { context.Response.StatusCode=401; return; }
            Session current;
            lock(sync) session=current=new Session(TokenPrefix+Convert.ToHexString(RandomNumberGenerator.GetBytes(32)),DateTimeOffset.UtcNow.AddHours(8));
            await context.Response.WriteAsJsonAsync(new { key=current.Token,firstName="مدیر",lastName="محلی",
                expireDate=current.Expires,forceChangePassword=false,multiLogin=false,userRole=101 },context.RequestAborted);
            return;
        }

        Session? active;
        lock(sync) active=session;
        if (active==null || active.Expires<=DateTimeOffset.UtcNow ||
            request.Headers.Authorization.Count!=1 || request.Headers.Authorization.ToString()!="Bearer "+active.Token ||
            request.Headers["UserRole"].Count!=1 || request.Headers["UserRole"].ToString()!="101")
        { context.Response.StatusCode=401; return; }

        if(request.Path==SessionPath && HttpMethods.IsGet(request.Method))
        {
            await context.Response.WriteAsJsonAsync(new { userGuid=identity.UserGuid,roleGuid=identity.RoleGuid,
                orgLocationGuid=identity.OrgLocationGuid,membershipGuid=membership,expires=active.Expires },context.RequestAborted);
            return;
        }
        if(request.Path==LogoutPath && HttpMethods.IsPost(request.Method))
        {
            lock(sync) if(ReferenceEquals(active,session)) session=null;
            context.Response.StatusCode=204;
            return;
        }
        if(request.Path.StartsWithSegments("/Report/LocalIdentity")) { context.Response.StatusCode=404; return; }

        identity.Attach(context);
        context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{
            new Claim("Id",identity.UserGuid.ToString()),new Claim("Username","local-admin"),
            new Claim("UserRoles","101"),new Claim("OrgLocationGUID",identity.OrgLocationGuid.ToString())
        },"ReportLocalDevelopment"));
        // Audit must use the configured user and the verified peer, not arbitrary client headers.
        request.Headers["ClientIpAddresss"]=context.Connection.RemoteIpAddress!.ToString();
        await next(context);
    }
}
