using System.Text.Json.Serialization;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Endpoints;

public sealed record IndependentQueryExportBody(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,string Format,IReadOnlyList<ReportParameterInput>? Inputs=null);

public static class IndependentQueryExportHttp
{
    private static readonly SemaphoreSlim Slots=new(2,2);

    public static RouteGroupBuilder MapIndependentQueryExports(this IEndpointRouteBuilder endpoints)
    {
        var group=endpoints.MapGroup("/Report/IndependentQueryExports").WithTags("IndependentQueryExports");
        group.MapPost("/Download",Download).WithName("IndependentQueryExportDownload")
            .WithMetadata(new IndependentReportRequestMetadata(typeof(IndependentQueryExportBody)))
            .Produces(200,contentType:"application/octet-stream",additionalContentTypes:new[]{
                "application/zip","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","application/pdf"})
            .Produces<IndependentReportHttpError>(400).Produces<IndependentReportHttpError>(401)
            .Produces<IndependentReportHttpError>(413).Produces<IndependentReportHttpError>(415)
            .Produces<IndependentReportHttpError>(429).Produces<IndependentReportHttpError>(500)
            .Produces<IndependentReportHttpError>(503);
        return group;
    }

    private static IResult Error(int status,string message)=>Results.Json(new IndependentReportHttpError(message),statusCode:status);

    public static async Task<IResult> Download(HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        if(context.User.Identity?.IsAuthenticated!=true)return Error(401,"ابتدا وارد سامانه شوید.");
        if(!await Slots.WaitAsync(0,ct))return Error(429,"ظرفیت تولید خروجی پر است؛ دوباره تلاش کنید.");
        try
        {
            return await IndependentReportHttp.Run<IndependentQueryExportBody,IndependentRequestExportFile>(
                context,async(body,token)=>{
                    var exporter=context.RequestServices.GetRequiredService<IndependentRequestExport>();
                    return await exporter.Download(body.ReportGuid,body.ExpectedRevisionGuid,body.Format,body.Inputs,token);
                },ct,file=>{
                    context.Response.RegisterForDispose(file.Workspace);
                    context.Response.Headers["X-Content-Type-Options"]="nosniff";
                    return Results.File(file.Content,file.ContentType,file.FileName,enableRangeProcessing:false);
                },600,ex=>ReportPdfFailure.PublicMessage(ex) is { } message?Error(503,message):null);
        }
        finally{Slots.Release();}
    }
}
