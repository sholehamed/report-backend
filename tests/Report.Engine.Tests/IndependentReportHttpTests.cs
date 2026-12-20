using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Http;
using Infrastructure.Services;
using Web.Endpoints;
using Xunit;

namespace Report.Engine.Tests;

public class IndependentReportHttpTests
{
    private static DefaultHttpContext Context(string body,string contentType="application/json",bool knownLength=true)
    {
        var ctx=new DefaultHttpContext();
        var bytes=Encoding.UTF8.GetBytes(body);
        ctx.Request.Body=new MemoryStream(bytes);
        ctx.Request.ContentType=contentType;
        if(knownLength)ctx.Request.ContentLength=bytes.Length;
        return ctx;
    }

    private static void Check(HttpContext context,IResult result,int code)
    {
        Assert.Equal(code,Assert.IsAssignableFrom<IStatusCodeHttpResult>(result).StatusCode);
        Assert.Equal("no-store",context.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task ValidJsonInvokesWorkAndDefaultsPage()
    {
        var ctx=Context("{}");
        var result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(request,ct)=>
        {
            Assert.Equal(1,request.Page);
            Assert.False(ct.IsCancellationRequested);
            return Task.FromResult(42);
        },default);
        Check(ctx,result,200);
        Assert.Equal(42,Assert.IsType<int>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value));
    }

    [Theory]
    [InlineData("{", "application/json",400)]
    [InlineData("null","application/json",400)]
    [InlineData("{\"page\":1,\"routes\":[]}", "application/json",400)]
    [InlineData("{\"page\":1,\"organizationGuid\":\"00000000-0000-0000-0000-000000000001\"}", "application/json",400)]
    [InlineData("{}", "text/plain",415)]
    public async Task InvalidRequestsNeverInvokeWork(string body,string type,int code)
    {
        var ctx=Context(body,type);
        var called=false;
        var result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>
        {
            called=true;
            return Task.FromResult(0);
        },default);
        Assert.False(called);
        Check(ctx,result,code);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OversizedBodiesAreRejectedWithOrWithoutContentLength(bool knownLength)
    {
        var ctx=Context(new string(' ',IndependentReportHttp.MaxBodyBytes+1),knownLength:knownLength);
        var result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>
            throw new InvalidOperationException("must not invoke work"),default);
        Check(ctx,result,413);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExceptionsNeverEchoSensitiveDetails(bool serviceException)
    {
        var ctx=Context("{}");
        var result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>
            Task.FromException<int>(serviceException?new ServiceExeption("secret-sql"):new InvalidOperationException("secret-sql")),default);
        Check(ctx,result,serviceException?400:500);
        Assert.DoesNotContain("secret-sql",JsonSerializer.Serialize(Assert.IsAssignableFrom<IValueHttpResult>(result).Value));
    }

    [Fact]
    public async Task PdfRuntimeErrorsAreDistinctButOtherServiceErrorsRemainPrivate()
    {
        var ctx=Context("{}");
        var error=ReportPdfFailure.BrowserUnavailable();
        var result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>Task.FromException<int>(error),default,
            serviceFailure:ex=>ReportPdfFailure.PublicMessage(ex) is { } message?Results.Json(new IndependentReportHttpError(message),statusCode:503):null);
        Check(ctx,result,503);
        Assert.Contains("ExecutablePath",Assert.IsType<IndependentReportHttpError>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value).Message);
        ctx=Context("{}");
        result=await IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>Task.FromException<int>(new ServiceExeption("private-sql")),default,
            serviceFailure:ex=>ReportPdfFailure.PublicMessage(ex) is { } message?Results.Json(new IndependentReportHttpError(message),statusCode:503):null);
        Check(ctx,result,400);
        Assert.DoesNotContain("private-sql",Assert.IsType<IndependentReportHttpError>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value).Message);
    }

    [Fact]
    public async Task RequestAbortedPropagatesWithoutExecuting()
    {
        var ctx=Context("{}");
        using var cts=new CancellationTokenSource();
        cts.Cancel();
        ctx.RequestAborted=cts.Token;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>
            IndependentReportHttp.Run<IndependentReportListQuery,int>(ctx,(r,ct)=>
                throw new InvalidOperationException("must not invoke work"),default));
        Assert.Equal("no-store",ctx.Response.Headers.CacheControl.ToString());
    }
    [Theory]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"document\":{\"contractVersion\":1,\"tables\":[]}}")]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"document\":{\"contractVersion\":1,\"tables\":[],\"rows\":[]}}")]
    public async Task LayoutSaveRequiresExplicitRevisionAndRejectsNestedUnknownMembers(string body)
    {
        var ctx=Context(body);
        var called=false;
        var result=await IndependentReportHttp.Run<IndependentLayoutSaveCommand,int>(ctx,(r,ct)=>
        {
            called=true;return Task.FromResult(0);
        },default);
        Assert.False(called);Check(ctx,result,400);
    }

    [Fact]
    public async Task VisualLayoutRequiresExplicitResetAndRevision()
    {
        var ctx=Context("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"visualLayout\":null}");
        var result=await IndependentReportHttp.Run<IndependentVisualLayoutSaveCommand,int>(ctx,(r,ct)=>{
            Assert.Null(r.ExpectedRevisionGuid);Assert.Null(r.VisualLayout);return Task.FromResult(1);
        },default);
        Check(ctx,result,200);
    }

    [Fact]
    public async Task LayoutSaveAcceptsExplicitNullRevisionForInitialCreate()
    {
        var ctx=Context("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"document\":{\"contractVersion\":1,\"tables\":[]}}");
        var result=await IndependentReportHttp.Run<IndependentLayoutSaveCommand,IndependentLayoutState>(ctx,(r,ct)=>
        {
            Assert.Null(r.ExpectedRevisionGuid);
            Assert.Equal(1,r.Document.ContractVersion);
            Assert.Empty(r.Document.Tables);
            return Task.FromResult(new IndependentLayoutState(r.ReportGuid,Guid.NewGuid(),r.Document));
        },default);
        Check(ctx,result,200);
        var saved=Assert.IsType<IndependentLayoutState>(Assert.IsAssignableFrom<IValueHttpResult>(result).Value);
        Assert.NotNull(saved.RevisionGuid);Assert.Empty(saved.Document!.Tables);
    }


    [Theory]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"settings\":null}")]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null}")]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"settings\":{\"css\":\"body{color:red}\"}}")]
    [InlineData("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"settings\":null,\"organizationGuid\":\"00000000-0000-0000-0000-000000000001\"}")]
    public async Task PrintSaveRequiresExplicitRevisionAndSettingsAndRejectsUnknownFields(string body)
    {
        var ctx=Context(body);
        var called=false;
        var result=await IndependentReportHttp.Run<IndependentPrintSettingsSaveCommand,int>(ctx,(r,ct)=>
        {
            called=true;return Task.FromResult(0);
        },default);
        Assert.False(called);Check(ctx,result,400);
    }

    [Fact]
    public async Task PrintSaveAcceptsExplicitReset()
    {
        var ctx=Context("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"expectedRevisionGuid\":null,\"settings\":null}");
        var result=await IndependentReportHttp.Run<IndependentPrintSettingsSaveCommand,int>(ctx,(r,ct)=>
        {
            Assert.Null(r.Settings);Assert.Null(r.ExpectedRevisionGuid);
            return Task.FromResult(42);
        },default);
        Check(ctx,result,200);
    }

    [Fact]
    public async Task FontPreviewRejectsClientScopeAndPathsBeforeInvokingWork()
    {
        var ctx=Context("{\"reportGuid\":\"00000000-0000-0000-0000-000000000001\",\"reference\":{\"familyId\":\"vazirmatn\",\"versionId\":\"x\",\"path\":\"local\"}}");
        var result=await IndependentReportHttp.Run<IndependentPrintFontPreviewQuery,int>(ctx,(r,ct)=>
            throw new InvalidOperationException("must not invoke work"),default);
        Check(ctx,result,400);
    }
}
