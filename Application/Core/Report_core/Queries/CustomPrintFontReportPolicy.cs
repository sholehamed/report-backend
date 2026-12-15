using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Report consumption is independent of permission to upload or manage fonts.
// The caller must separately authorize the report and its sources.
public static class CustomPrintFontReportPolicy
{
    public static bool Enabled(IConfiguration configuration)
        =>configuration.GetValue<bool>("ReportExport:Fonts:EnableCustomReportFonts");

    public static bool AllowsRole(IConfiguration configuration,Guid? role)
        =>Enabled(configuration)&&role.HasValue&&role.Value!=Guid.Empty&&
            configuration.GetSection("ReportExport:Fonts:ReportUseRoles").GetChildren()
                .Any(c=>Guid.TryParse(c.Value,out var id)&&id==role.Value);

    public static CustomPrintFontScope RequireScope(IConfiguration configuration,Guid? role,Guid organization)
    {
        if(!AllowsRole(configuration,role)||organization==Guid.Empty)throw CustomPrintFontContract.Denied();
        return new(organization,role!.Value);
    }

    public static PrintFontDescriptor Project(Guid organization,CustomPrintFontDescriptor descriptor)
    {
        if(descriptor==null)throw CustomPrintFontContract.Denied();
        CustomPrintFontContract.CheckDescriptor(organization,descriptor.Reference,descriptor);
        return new(descriptor.Reference,descriptor.DisplayName,false,descriptor.BoldSha256!=null,
            descriptor.RegularSha256,descriptor.BoldSha256??string.Empty);
    }
}
