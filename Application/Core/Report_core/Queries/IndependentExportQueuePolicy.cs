using Application.Common.Exceptions;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Internal admission policy; does not constrain report rows, cells or output bytes.
// All repository instances sharing a metadata database must use the same policy.
public sealed record IndependentExportQueuePolicy(int MaxActive=128,int MaxActivePerOrganization=32,
    int MaxRunning=4,int MaxRunningPerOrganization=2)
{
    public IndependentExportQueuePolicy Validate()
    {
        if(MaxActive is <1 or >10000||MaxActivePerOrganization<1||MaxActivePerOrganization>MaxActive||
            MaxRunning is <1 or >128||MaxRunning>MaxActive||
            MaxRunningPerOrganization<1||MaxRunningPerOrganization>MaxRunning||
            MaxRunningPerOrganization>MaxActivePerOrganization)
            throw new ServiceExeption("تنظیمات ظرفیت صف خروجی گزارش معتبر نیست.");
        return this;
    }

    public static IndependentExportQueuePolicy Load(IConfiguration configuration)
    {
        var section=configuration.GetSection("ReportExport:Jobs");
        return new IndependentExportQueuePolicy(section.GetValue("MaxActive",128),
            section.GetValue("MaxActivePerOrganization",32),section.GetValue("MaxRunning",4),
            section.GetValue("MaxRunningPerOrganization",2)).Validate();
    }
}
