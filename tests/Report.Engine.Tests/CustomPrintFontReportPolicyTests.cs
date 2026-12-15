using System.Security.Cryptography;
using System.Text;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontReportPolicyTests
{
    private static IConfiguration Config(bool enabled,Guid author,Guid reader)
        =>new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ReportExport:Fonts:EnableCustomReportFonts"]=enabled.ToString(),
            ["ReportExport:Fonts:EnableCustomAuthoring"]="true",
            ["ReportExport:Fonts:AuthorRoles:0"]=author.ToString(),
            ["ReportExport:Fonts:ReportUseRoles:0"]=reader.ToString()
        }).Build();

    [Fact]
    public void ReportUseIsDefaultOffAndIndependentOfAuthoring()
    {
        var author=Guid.NewGuid();var reader=Guid.NewGuid();var org=Guid.NewGuid();
        var config=Config(false,author,reader);
        Assert.False(CustomPrintFontReportPolicy.AllowsRole(config,reader));
        Assert.False(CustomPrintFontReportPolicy.AllowsRole(new ConfigurationBuilder().Build(),reader));
        config["ReportExport:Fonts:EnableCustomReportFonts"]="true";
        Assert.False(CustomPrintFontReportPolicy.AllowsRole(config,author));
        Assert.False(CustomPrintFontReportPolicy.AllowsRole(config,null));
        Assert.False(CustomPrintFontReportPolicy.AllowsRole(config,Guid.Empty));
        Assert.Equal(new CustomPrintFontScope(org,reader),CustomPrintFontReportPolicy.RequireScope(config,reader,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontAuthorization.RequireScope(config,reader,org));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontReportPolicy.RequireScope(config,reader,Guid.Empty));
        config["ReportExport:Fonts:EnableCustomAuthoring"]="false";
        Assert.True(CustomPrintFontReportPolicy.AllowsRole(config,reader));
        config["ReportExport:Fonts:ReportUseRoles:0"]=author.ToString();
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontReportPolicy.RequireScope(config,reader,org));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ReportCatalogRetainsExactVersionAndRejectsOtherOrganizations(bool bold)
    {
        var org=Guid.NewGuid();var role=Guid.NewGuid();
        var family=CustomPrintFontContract.FamilyId(Guid.NewGuid());
        var regular=new string('a',64);
        var boldHash=bold?new string('b',64):null;
        var version=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            "print-font-v1:"+regular+":"+(boldHash??"none")))).ToLowerInvariant();
        var reference=new PrintFontReference(family,version);
        var descriptor=new CustomPrintFontDescriptor(org,role,reference,"فونت نمونه","Licensed",
            "ttf",regular,bold?"otf":null,boldHash);
        var result=CustomPrintFontReportPolicy.Project(org,descriptor);
        Assert.Equal(reference,result.Reference);
        Assert.False(result.BuiltIn);
        Assert.Equal(bold,result.HasBold);
        Assert.Equal(regular,result.RegularSha256);
        Assert.Equal(boldHash??string.Empty,result.BoldSha256);
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontReportPolicy.Project(Guid.NewGuid(),descriptor));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontReportPolicy.Project(org,descriptor with{RegularSha256=new string('c',64)}));
        var settings=IndependentPrintSettingsContract.Default with{Font=result.Reference};
        Assert.Equal(reference,IndependentPrintSettingsContract.Resolve(settings).Settings.Font);
    }
}
