using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontManagementTests
{
    [Fact]
    public void MetadataRequiresExplicitRightsAndBoundedNoncontrolText()
    {
        var input=new CustomPrintFontUploadMetadata("  فونت نمونه  ","  Licensed  ",true);
        var normalized=CustomPrintFontManagementContract.Validate(input);
        Assert.Equal("فونت نمونه",normalized.DisplayName);
        Assert.Equal("Licensed",normalized.LicenseDeclaration);
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Validate(input with{ConfirmsEmbeddingRights=false}));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Validate(input with{DisplayName=" "}));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Validate(input with{DisplayName=new string('x',257)}));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Validate(input with{LicenseDeclaration=new string('x',2049)}));
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Validate(input with{LicenseDeclaration="line\nnext"}));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ManagementProjectionDoesNotExposePrivateScopeOrStorageDetails(bool bold)
    {
        var org=Guid.NewGuid();var role=Guid.NewGuid();var family=Guid.NewGuid();
        var regular=new string('a',64);
        var boldHash=bold?new string('b',64):null;
        var version=Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(
            "print-font-v1:"+regular+":"+(boldHash??"none")))).ToLowerInvariant();
        var reference=new PrintFontReference(CustomPrintFontContract.FamilyId(family),version);
        var descriptor=new CustomPrintFontDescriptor(org,role,reference,"فونت نمونه","Licensed",
            "ttf",regular,bold?"otf":null,boldHash);
        var item=CustomPrintFontManagementContract.Project(descriptor);
        Assert.Equal(reference,item.Reference);
        Assert.Equal(bold,item.HasBold);
        Assert.Equal(boldHash,item.BoldSha256);
        var json=JsonSerializer.Serialize(item,new JsonSerializerOptions(JsonSerializerDefaults.Web));
        using var document=JsonDocument.Parse(json);
        var properties=document.RootElement.EnumerateObject().Select(p=>p.Name).ToHashSet();
        Assert.True(properties.SetEquals(new[]{"reference","displayName","licenseDeclaration","regularFormat",
            "regularSha256","hasBold","boldFormat","boldSha256"}));
        Assert.DoesNotContain(org.ToString(),json);
        Assert.DoesNotContain(role.ToString(),json);
        Assert.Throws<ServiceExeption>(()=>CustomPrintFontManagementContract.Project(descriptor with{RegularSha256=new string('c',64)}));
    }
}
