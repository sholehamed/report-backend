using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Net;

namespace Application.Repository;

// Established exclusively by the opt-in local host middleware, never by request claims/headers.
public sealed record LocalDevelopmentIdentity(Guid UserGuid, Guid RoleGuid, Guid OrgLocationGuid)
{
    private static readonly object Key = new();
    public const string EnabledKey = "Report:LocalIdentity:Enabled";
    public static bool Enabled(IConfiguration configuration) => configuration.GetValue<bool>(EnabledKey);
    public static bool IsLoopback(HttpContext? context) =>
        context?.Connection.RemoteIpAddress is { } remote && IPAddress.IsLoopback(remote) &&
        context.Connection.LocalIpAddress is { } local && IPAddress.IsLoopback(local);

    public void Attach(HttpContext context) => context.Items[Key] = this;

    public static LocalDevelopmentIdentity? Resolve(HttpContext? context, IHostEnvironment environment, IConfiguration configuration)
    {
        if (!Enabled(configuration) || !environment.IsDevelopment() || !IsLoopback(context)) return null;
        return context!.Items.TryGetValue(Key, out var value) ? value as LocalDevelopmentIdentity : null;
    }
}
