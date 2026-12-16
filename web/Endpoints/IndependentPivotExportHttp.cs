using System.Text.Json.Serialization;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Endpoints;

public sealed record IndependentPivotExportBody(Guid ReportGuid,
    [property:JsonRequired] Guid ExpectedRevisionGuid,Guid DatasetGuid,string Format,
    IReadOnlyList<ReportParameterInput>? Inputs=null);

// Explicit composition-root opt-in. Never map this through the demo-role
// report group. Requires validated HTTP identity plus authoritative membership.
public static class IndependentPivotExportHttp
{
    private static readonly SemaphoreSlim Slots=new(2,2);
    public static RouteGroupBuilder MapIndependentPivotExports(this IEndpointRouteBuilder endpoints)
    {
        var group=endpoints.MapGroup("/Report/IndependentPivotExports").WithTags("IndependentPivotExports");
        group.MapPost("/Download",Download).WithName("IndependentPivotExportDownload")
            .WithMetadata(new IndependentReportRequestMetadata(typeof(IndependentPivotExportBody)))
            .Produces(200,contentType:"application/octet-stream",additionalContentTypes:new[]{
                "text/csv","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","application/pdf"})
            .Produces<IndependentReportHttpError>(400).Produces<IndependentReportHttpError>(401)
            .Produces<IndependentReportHttpError>(404).Produces<IndependentReportHttpError>(413)
            .Produces<IndependentReportHttpError>(415).Produces<IndependentReportHttpError>(429)
            .Produces<IndependentReportHttpError>(500).Produces<IndependentReportHttpError>(503);
        return group;
    }

    private static IResult Error(int status)=>Results.Json(new IndependentReportHttpError(
        "درخواست خروجی جدول متقاطع معتبر نیست یا در دسترس نیست."),statusCode:status);

    private static bool Enabled(IConfiguration configuration)=>IndependentPivotExportService.Enabled(configuration)&&
        configuration.GetValue<bool>("ReportExport:Pivot:Http:Enabled");

    public static async Task<IResult> Download(HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        var config=context.RequestServices.GetRequiredService<IConfiguration>();
        if(!Enabled(config))return Error(404);
        if(context.User.Identity?.IsAuthenticated!=true)return Error(401);
        var caller=context.RequestServices.GetService<IIndependentExportAuthenticatedCaller>();
        var factory=context.RequestServices.GetService<IndependentExportJobScopeFactory>();
        if(caller==null||factory==null)return Error(503);
        if(!await Slots.WaitAsync(0,ct))return Error(429);
        try
        {
            return await IndependentReportHttp.Run<IndependentPivotExportBody,IndependentPivotDownload>(context,async(body,token)=>{
                void Check()
                {
                    token.ThrowIfCancellationRequested();
                    if(!Enabled(config)||context.User.Identity?.IsAuthenticated!=true)throw new ServiceExeption("خروجی در دسترس نیست.");
                }
                Check();
                var owner=await caller.Resolve(token);
                if(owner==null)throw new ServiceExeption("خروجی در دسترس نیست.");
                var result=await factory.RenderPivot(owner,body.ReportGuid,body.ExpectedRevisionGuid,body.DatasetGuid,body.Format,body.Inputs,token);
                if(await caller.Resolve(token)!=owner)throw new ServiceExeption("خروجی در دسترس نیست.");
                Check();
                context.Response.Headers["X-Content-Type-Options"]="nosniff";
                return result;
            },ct,result=>Results.File(result.Bytes,result.ContentType,result.FileName,enableRangeProcessing:false),90);
        }
        finally{Slots.Release();}
    }
}
