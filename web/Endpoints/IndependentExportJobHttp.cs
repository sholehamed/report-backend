using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Infrastructure.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace Web.Endpoints;

public sealed record IndependentExportEnqueueBody(Guid ReportGuid,Guid? ExpectedRevision,string Format,
    Guid IdempotencyKey,IReadOnlyList<ReportParameterInput>? Inputs);
public sealed record IndependentExportCancelBody(long Revision);

// Explicit opt-in mapping only: intentionally not an EndpointGroupBase subclass.
// Production must not map this until verified Identity adapters and dedicated
// request-scoped services are installed. Never use development demo identity.
public static class IndependentExportJobHttp
{
    public static RouteGroupBuilder MapIndependentExportJobs(this IEndpointRouteBuilder endpoints)
    {
        var group=endpoints.MapGroup("/Report/IndependentExportJobs").WithTags("IndependentExportJobs");
        group.MapPost("/",Enqueue).WithName("IndependentExportJobEnqueue")
            .WithMetadata(new IndependentReportRequestMetadata(typeof(IndependentExportEnqueueBody)))
            .Produces<IndependentExportJobView>(200);
        group.MapGet("/History",History).WithName("IndependentExportJobHistory")
            .Produces<IndependentExportJobHistory>(200);
        group.MapGet("/{id:guid}",Status).WithName("IndependentExportJobStatus")
            .Produces<IndependentExportJobView>(200);
        group.MapPost("/{id:guid}/Cancel",Cancel).WithName("IndependentExportJobCancel")
            .WithMetadata(new IndependentReportRequestMetadata(typeof(IndependentExportCancelBody)))
            .Produces<IndependentExportJobView>(200);
        group.MapGet("/{id:guid}/Download",Download).WithName("IndependentExportJobDownload");
        return group;
    }

    private static IResult Error(int status)=>Results.Json(new IndependentReportHttpError(
        "درخواست خروجی گزارش معتبر نیست یا در دسترس نیست."),statusCode:status);

    private static IResult? Gate(HttpContext context,bool admission=false)
    {
        context.Response.Headers.CacheControl="no-store";
        var config=context.RequestServices.GetRequiredService<IConfiguration>();
        if(!config.GetValue<bool>("ReportExport:Jobs:Enabled")||
            !config.GetValue<bool>("ReportExport:Jobs:Management:Enabled")||
            !config.GetValue<bool>("ReportExport:Jobs:Http:Enabled")||
            (admission&&!config.GetValue<bool>("ReportExport:Jobs:Admission:Enabled")))return Error(404);
        if(context.User.Identity?.IsAuthenticated!=true)return Error(401);
        return null;
    }

    public static Task<IResult> Enqueue(HttpContext context,CancellationToken ct)
    {
        var denied=Gate(context,true);
        if(denied!=null)return Task.FromResult(denied);
        var admission=context.RequestServices.GetService<IndependentExportJobAdmission>();
        if(admission==null)return Task.FromResult(Error(503));
        return IndependentReportHttp.Run<IndependentExportEnqueueBody,IndependentExportJobView>(context,
            (body,token)=>admission.Enqueue(body.ReportGuid,body.ExpectedRevision,body.Format,body.IdempotencyKey,body.Inputs,token),ct);
    }

    public static Task<IResult> Cancel(HttpContext context,Guid id,CancellationToken ct)
    {
        var denied=Gate(context);
        if(denied!=null)return Task.FromResult(denied);
        var management=context.RequestServices.GetService<IndependentExportJobManagement>();
        if(management==null)return Task.FromResult(Error(503));
        return IndependentReportHttp.Run<IndependentExportCancelBody,IndependentExportJobView>(context,
            (body,token)=>management.Cancel(id,body.Revision,token),ct);
    }

    private static async Task<IResult> Read(HttpContext context,
        Func<IndependentExportJobManagement,CancellationToken,Task<IResult>> work,CancellationToken ct)
    {
        var denied=Gate(context);
        if(denied!=null)return denied;
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct,context.RequestAborted);
        budget.CancelAfter(TimeSpan.FromSeconds(90));
        try
        {
            var management=context.RequestServices.GetService<IndependentExportJobManagement>();
            if(management==null)return Error(503);
            return await work(management,budget.Token);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested||context.RequestAborted.IsCancellationRequested){throw;}
        catch(OperationCanceledException){return Error(400);}
        catch(ServiceExeption){return Error(404);}
        catch(Exception){return Error(500);}
    }

    public static Task<IResult> History(HttpContext context,CancellationToken ct)
        =>Read(context,async(service,token)=>
        {
            var query=context.Request.Query;
            if(query.Count!=2||query["reportGuid"].Count!=1||query["page"].Count!=1||
                !Guid.TryParseExact(query["reportGuid"].ToString(),"D",out var report)||report==Guid.Empty||
                !int.TryParse(query["page"].ToString(),System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,out var page)||
                page is <1 or >IndependentExportJobRepository.HistoryMaxPage)return Error(400);
            return Results.Ok(await service.History(report,page,token));
        },ct);

    public static Task<IResult> Status(HttpContext context,Guid id,CancellationToken ct)
        =>Read(context,async(service,token)=>Results.Ok(await service.Status(id,token)),ct);

    public static Task<IResult> Download(HttpContext context,Guid id,CancellationToken ct)
        =>Read(context,async(service,token)=>
        {
            // Derive the transport format only from authorized immutable metadata.
            var status=await service.Status(id,token);
            if(!status.CanDownload)return Error(404);
            var (mime,extension)=status.Format switch
            {
                "csv"=>("application/zip","zip"),
                "xlsx"=>("application/vnd.openxmlformats-officedocument.spreadsheetml.sheet","xlsx"),
                "pdf"=>("application/pdf","pdf"),
                _=>("","")
            };
            if(extension.Length==0)return Error(404);
            var stream=await service.Download(id,token);
            try
            {
                token.ThrowIfCancellationRequested();
                // No ranges, paths, report titles or user-provided filenames.
                // ASP.NET owns stream disposal after the result is executed.
                return Results.File(stream,mime,"report-"+id.ToString("N")+"."+extension,enableRangeProcessing:false);
            }
            catch{await stream.DisposeAsync();throw;}
        },ct);
}
