using System.Net.Http;
using System.Text;
using Application.Common.Exceptions;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public class CustomPrintFontMultipartTests
{
    private static MultipartFormDataContent Form(bool regular=true,bool bold=false)
    {
        var form=new MultipartFormDataContent("font-fixture-boundary");
        form.Add(new StringContent(" فونت نمونه ",Encoding.UTF8),"displayName");
        form.Add(new StringContent(" Licensed ",Encoding.UTF8),"licenseDeclaration");
        form.Add(new StringContent("true"),"confirmsEmbeddingRights");
        if(regular)form.Add(new ByteArrayContent(new byte[]{1,2,3,4}),"regular","regular.ttf");
        if(bold)form.Add(new ByteArrayContent(new byte[]{5,6,7}),"bold","bold.ttf");
        return form;
    }

    private static async Task<DefaultHttpContext> Context(MultipartFormDataContent form,IServiceProvider services)
    {
        var ctx=new DefaultHttpContext{RequestServices=services};
        var bytes=await form.ReadAsByteArrayAsync();
        ctx.Request.Body=new MemoryStream(bytes,writable:false);
        ctx.Request.ContentLength=bytes.Length;
        ctx.Request.ContentType=form.Headers.ContentType!.ToString();
        return ctx;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ActualMultipartBodyProducesIndependentRegularAndOptionalBoldStreams(bool bold)
    {
        using var services=new ServiceCollection().BuildServiceProvider();
        using var form=Form(bold:bold);
        var context=await Context(form,services);
        using var upload=await CustomPrintFontMultipart.Read(context,1024,default);
        Assert.Equal("فونت نمونه",upload.Metadata.DisplayName);
        Assert.Equal("Licensed",upload.Metadata.LicenseDeclaration);
        Assert.True(upload.Metadata.ConfirmsEmbeddingRights);
        Assert.Equal(0,upload.Regular.Position);
        Assert.False(upload.Regular.CanWrite);
        if(bold)
        {
            Assert.NotNull(upload.Bold);
            Assert.Equal(0,upload.Bold!.Position);
            Assert.Equal(5,upload.Bold.ReadByte());
            Assert.Equal(1,upload.Regular.ReadByte());
            Assert.Equal(6,upload.Bold.ReadByte());
            Assert.Equal(2,upload.Regular.ReadByte());
        }
        else
        {
            Assert.Null(upload.Bold);
            Assert.Equal(1,upload.Regular.ReadByte());
        }
    }

    [Theory]
    [InlineData("missing")]
    [InlineData("duplicate-file")]
    [InlineData("duplicate-metadata")]
    [InlineData("unknown-field")]
    [InlineData("unknown-file")]
    [InlineData("empty-file")]
    public async Task UnexpectedMultipartPartsFailClosed(string kind)
    {
        using var services=new ServiceCollection().BuildServiceProvider();
        using var form=Form(regular:kind is not ("missing" or "empty-file"));
        switch(kind)
        {
            case "duplicate-file":form.Add(new ByteArrayContent(new byte[]{9}),"regular","second.ttf");break;
            case "duplicate-metadata":form.Add(new StringContent("duplicate"),"displayName");break;
            case "unknown-field":form.Add(new StringContent("extra"),"extra");break;
            case "unknown-file":form.Add(new ByteArrayContent(new byte[]{9}),"extra","extra.ttf");break;
            case "empty-file":form.Add(new ByteArrayContent(Array.Empty<byte>()),"regular","empty.ttf");break;
        }
        var context=await Context(form,services);
        await Assert.ThrowsAsync<ServiceExeption>(()=>CustomPrintFontMultipart.Read(context,1024,default));
    }

    [Fact]
    public async Task MultipartSectionCannotExceedConfiguredFaceLimit()
    {
        using var services=new ServiceCollection().BuildServiceProvider();
        using var form=Form(regular:false);
        form.Add(new ByteArrayContent(new byte[1025]),"regular","large.ttf");
        var context=await Context(form,services);
        var error=await Record.ExceptionAsync(()=>CustomPrintFontMultipart.Read(context,1024,default));
        Assert.True(error is InvalidDataException or ServiceExeption,error?.ToString());
    }
}
