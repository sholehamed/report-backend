using System.Text.Json.Serialization;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Endpoints;

public sealed record IndependentQueryExportBody(Guid ReportGuid,
    [property:JsonRequired] Guid? ExpectedRevisionGuid,string Format,IReadOnlyList<ReportParameterInput>? Inputs=null,bool ClientPdf=false,int? Page=null,int PageSize=50);

public static class IndependentQueryExportHttp
{
    private static readonly SemaphoreSlim Slots=new(2,2);

    public static RouteGroupBuilder MapIndependentQueryExports(this IEndpointRouteBuilder endpoints)
    {
        var group=endpoints.MapGroup("/Report/IndependentQueryExports").WithTags("IndependentQueryExports");
        group.MapPost("/Download",Download).WithName("IndependentQueryExportDownload")
            .WithMetadata(new IndependentReportRequestMetadata(typeof(IndependentQueryExportBody)))
            .Produces(200,contentType:"application/octet-stream",additionalContentTypes:new[]{
                "application/zip","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","application/pdf","application/json"})
            .Produces<IndependentReportHttpError>(400).Produces<IndependentReportHttpError>(401)
            .Produces<IndependentReportHttpError>(413).Produces<IndependentReportHttpError>(415)
            .Produces<IndependentReportHttpError>(422).Produces<IndependentReportHttpError>(429).Produces<IndependentReportHttpError>(500);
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
            return await IndependentReportHttp.Run<IndependentQueryExportBody,IResult>(
                context,async(body,token)=>{
                    if(body.Format=="page")
                    {
                        if(body.ClientPdf||body.Page is null or <1||body.PageSize is not (25 or 50 or 100))
                            return Error(400,"صفحه گزارش معتبر نیست.");
                        return Results.Ok(await context.RequestServices.GetRequiredService<IndependentRequestExport>()
                            .Page(body.ReportGuid,body.ExpectedRevisionGuid,body.Inputs,body.Page.Value,body.PageSize,token));
                    }
                    if(body.Page!=null)return Error(400,"فرمت خروجی معتبر نیست.");
                    if(body.ClientPdf&&body.Format!="pdf")return Error(400,"فرمت خروجی معتبر نیست.");
                    var exporter=context.RequestServices.GetRequiredService<IndependentRequestExport>();
                    if(body.ClientPdf)
                    {
                        try{return Results.Ok(await exporter.PdfData(body.ReportGuid,body.ExpectedRevisionGuid,body.Inputs,token));}
                        catch(IndependentQueryPdfLimitException){return Error(422,IndependentQueryPdfLimitException.PublicMessage);}
                    }
                    var file=await exporter.Download(body.ReportGuid,body.ExpectedRevisionGuid,body.Format,body.Inputs,token);
                    context.Response.RegisterForDispose(file.Workspace);
                    context.Response.Headers["X-Content-Type-Options"]="nosniff";
                    return Results.File(file.Content,file.ContentType,file.FileName,enableRangeProcessing:false);
                },ct,result=>result,600);
        }
        finally{Slots.Release();}
    }
}
