using Application.Common.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Hosting;
using System.Net;

namespace Application.Repository;

public class ExternalService(IHttpContextAccessor accessor, IHostEnvironment environment, IConfiguration configuration)
{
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
