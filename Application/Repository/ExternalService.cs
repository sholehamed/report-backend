using Application.Common.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Net;

namespace Application.Repository;

public class ExternalService(IHttpContextAccessor accessor, IHostEnvironment environment, IConfiguration configuration)
{
    // Identity integration boundary. Replace ONLY this method with the company role resolver.
    // The value must be the GUID of the active role, not the membership gkey or user GUID.
    public Guid GetCurrentRoleGuid()
    {
        var context = accessor.HttpContext;
        if (environment.IsDevelopment() && configuration.GetValue<bool>("Report:EnableDemoRole")
            && context?.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)
            && long.TryParse(context.Request.Headers["UserRole"].ToString(),out var key))
        {
            var role = DemoIdentityRoles.Resolve(context.Request.Headers.Authorization.ToString(),key);
            if (role.HasValue) return role.Value;
        }
        // TODO(company): resolve the active membership through the real Identity service.
        throw new ServiceExeption("نقش جاری از Identity مشخص نیست.");
    }

    public Task<Guid> GetCurrentOrgLocation()
    {
        var context = accessor.HttpContext;
        // Only a validated authenticated principal can supply the production organization claim.
        if (context?.User.Identity?.IsAuthenticated == true)
        {
            var claims = context.User.Claims.Where(c => c.Type.Equals("OrgLocationGUID",StringComparison.OrdinalIgnoreCase))
                .Select(c => c.Value).Distinct().ToList();
            if (claims.Count == 1 && Guid.TryParse(claims[0],out var org) && org != Guid.Empty)
                return Task.FromResult(org);
        }
        // Explicit opt-in for a local development database. Never read a client organization header.
        if (environment.IsDevelopment() && configuration.GetValue<bool>("Report:EnableDemoOrganization")
            && context?.Connection.RemoteIpAddress is { } ip && IPAddress.IsLoopback(ip)
            && Guid.TryParse(configuration["Report:DemoOrganizationGuid"],out var demo) && demo != Guid.Empty)
            return Task.FromResult(demo);
        throw new ServiceExeption("سازمان جاری از Identity مشخص نیست؛ اجرای گزارش سازمانی متوقف شد.");
    }

    public async Task ValidateOrglocation(Guid orgLocationGUID)
    {
        if (await GetCurrentOrgLocation() != orgLocationGUID)
            throw new ServiceExeption("خطای امنیتی رخ داده است");
    }
}
