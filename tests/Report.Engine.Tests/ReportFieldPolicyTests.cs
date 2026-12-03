using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Xunit;
using Application.Repository;
namespace Report.Engine.Tests;
public class ReportFieldPolicyTests
{
    [Fact]
    public void MapsMockMembershipToRoleGuidWithoutTrustingArbitraryKeys()
    {
        Assert.Equal(Guid.Parse("00000000-0000-4000-8000-000000000102"),DemoIdentityRoles.Resolve("Bearer report-local-demo:demo-designer",20202));
        Assert.Null(DemoIdentityRoles.Resolve("Bearer report-local-demo:demo-viewer",101));
        Assert.Null(DemoIdentityRoles.Resolve("Bearer invalid",101));
        Assert.Equal(Guid.Parse("00000000-0000-4000-8000-000000000103"),DemoIdentityRoles.Resolve("Bearer report-local-demo:demo-admin",103));
    }
    [Theory]
    [InlineData("demo-hr",20404,104)]
    [InlineData("demo-finance",20505,105)]
    [InlineData("demo-operations",20606,106)]
    [InlineData("demo-restricted",20707,107)]
    public void NewAccountsMatchFrontendFixtures(string user,long key,int code)
    {
        var expected=Guid.Parse($"00000000-0000-4000-8000-{code:D12}");
        Assert.Equal(expected,DemoIdentityRoles.Resolve("Bearer report-local-demo:"+user,key));
        Assert.Equal(expected,DemoIdentityRoles.Resolve("Bearer report-local-demo:demo-admin",code));
        Assert.Null(DemoIdentityRoles.Resolve("Bearer report-local-demo:"+user,101));
        Assert.Equal(7,DemoIdentityRoles.Roles.Count);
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
