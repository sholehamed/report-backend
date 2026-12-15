using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontAuthorizationTests
{
    private static IConfiguration Config(bool enabled,params string[] roles)
    {
        var settings=new Dictionary<string,string?>{
            ["ReportExport:Fonts:EnableCustomAuthoring"]=enabled.ToString()
        };
        for(var i=0;i<roles.Length;i++)settings[$"ReportExport:Fonts:AuthorRoles:{i}"]=roles[i];
        return new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
    }

    [Fact]
    public void AuthoringRequiresExplicitFlagAndAllowedNonemptyServerRoleAndOrganization()
    {
        var role=Guid.NewGuid();var org=Guid.NewGuid();
        var config=Config(true,role.ToString(),"invalid");
        Assert.Equal(new CustomPrintFontScope(org,role),CustomPrintFontAuthorization.RequireScope(config,role,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(Config(false,role.ToString()),role,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(Config(true),role,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,null,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,Guid.Empty,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,Guid.NewGuid(),org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,role,Guid.Empty));
    }

    [Fact]
    public void RecheckDeniesChangedRoleOrganizationAndRevokedAuthoring()
    {
        var role=Guid.NewGuid();var anotherRole=Guid.NewGuid();var org=Guid.NewGuid();
        var config=Config(true,role.ToString(),anotherRole.ToString());
        var before=CustomPrintFontAuthorization.RequireScope(config,role,org);
        CustomPrintFontAuthorization.RequireUnchanged(before,CustomPrintFontAuthorization.RequireScope(config,role,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireUnchanged(before,
            CustomPrintFontAuthorization.RequireScope(config,anotherRole,org)));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireUnchanged(before,
            CustomPrintFontAuthorization.RequireScope(config,role,Guid.NewGuid())));
        config["ReportExport:Fonts:EnableCustomAuthoring"]="false";
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,role,org));
        config["ReportExport:Fonts:EnableCustomAuthoring"]="true";
        config["ReportExport:Fonts:AuthorRoles:0"]=anotherRole.ToString();
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,role,org));
    }
}
