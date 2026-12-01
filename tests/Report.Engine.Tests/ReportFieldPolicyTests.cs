using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Xunit;
namespace Report.Engine.Tests;
public class ReportFieldPolicyTests
{
    [Fact]
    public void MapsMockMembershipToRoleGuidWithoutTrustingArbitraryKeys()
    {
        Assert.Equal(Guid.Parse("00000000-0000-4000-8000-000000000102"),CurrentReportRole.ResolveDemo("Bearer report-local-demo:demo-designer",20202));
        Assert.Null(CurrentReportRole.ResolveDemo("Bearer report-local-demo:demo-viewer",101));
        Assert.Null(CurrentReportRole.ResolveDemo("Bearer invalid",101));
        Assert.Equal(Guid.Parse("00000000-0000-4000-8000-000000000103"),CurrentReportRole.ResolveDemo("Bearer report-local-demo:demo-admin",103));
    }
    [Fact]
    public void RejectsUnpermittedOutputOrConditionField()
    {
        var allowed=Guid.NewGuid();var denied=Guid.NewGuid();
        ReportFieldPolicy.ValidateFields(new[]{allowed},new[]{allowed});
        Assert.Throws<ServiceExeption>(()=>ReportFieldPolicy.ValidateFields(new[]{allowed,denied},new[]{allowed}));
        Assert.Throws<ServiceExeption>(()=>ReportFieldPolicy.ValidateFields(new[]{allowed},Array.Empty<Guid>()));
    }
}
