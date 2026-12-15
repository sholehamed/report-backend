using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record CustomPrintFontScope(Guid Organization,Guid Role);

// Accept only server-resolved identity values. This policy does not authenticate
// requests or replace the company's active membership resolver.
public static class CustomPrintFontAuthorization
{
    public static void RequireAuthoringEnabled(IConfiguration configuration)
    {
        if(!configuration.GetValue<bool>("ReportExport:Fonts:EnableCustomAuthoring"))
            throw CustomPrintFontContract.Denied();
    }

    public static Guid RequireAuthorRole(IConfiguration configuration,Guid? resolvedRole)
    {
        RequireAuthoringEnabled(configuration);
        if(!resolvedRole.HasValue||resolvedRole.Value==Guid.Empty)
            throw CustomPrintFontContract.Denied();
        var allowed=configuration.GetSection("ReportExport:Fonts:AuthorRoles").GetChildren()
            .Any(c=>Guid.TryParse(c.Value,out var id)&&id==resolvedRole.Value);
        if(!allowed)throw CustomPrintFontContract.Denied();
        return resolvedRole.Value;
    }

    public static CustomPrintFontScope RequireScope(IConfiguration configuration,Guid? resolvedRole,Guid resolvedOrganization)
    {
        var role=RequireAuthorRole(configuration,resolvedRole);
        if(resolvedOrganization==Guid.Empty)throw CustomPrintFontContract.Denied();
        return new(resolvedOrganization,role);
    }

    public static void RequireUnchanged(CustomPrintFontScope before,CustomPrintFontScope current)
    {
        if(before!=current||current.Organization==Guid.Empty||current.Role==Guid.Empty)
            throw CustomPrintFontContract.Denied();
    }
}
