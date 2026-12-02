using Application.Common.Models;
using Application.Core.Report_core.Commands.CreateReport;
using Application.Core.Report_core.Commands.UpdateReport;
using Application.Core.Report_core.Commands.DeleteReport;
using Application.Core.Report_core.Commands.ReportCreateFromDesigner;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;

public class Report : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(ReportFindAll, "FindAll")
            .MapPost(GetReportWithPagination, "BindPaging")
            .MapPost(CreateReport)
            .MapPost(CreateFromDesigner, "CreateFromDesigner")
            .MapPut(UpdateReport)
            .MapGet(GetReportById, "{Guid}")
            .MapGet(GetTableConfig, "GetTableConfig/{reportId}")
            .MapGet(GetQuery, "GetQuery/{Guid}")
            .MapGet(GetOutputDesign,"OutputDesign/{reportGuid:guid}")
            .MapPut(SaveOutputDesign,"OutputDesign")
            .MapPost(GetQueryResult, "GetQueryResult/{reportId}")
            .MapDelete(DeleteReport, "{Guid}")
            ;
    }

    public async Task<Ok<OutputDesignDto>> GetOutputDesign(ISender sender,Guid reportGuid,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(new GetOutputDesignQuery(reportGuid),ct));
    public async Task<Ok<OutputDesignDto>> SaveOutputDesign(ISender sender,SaveOutputDesignCommand command,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(command,ct));

    [OpenApiOperation("", "دریافت کانفیگ جدول گززارش")]
    public async Task<Ok<ICollection<TableConfig>>> GetTableConfig(ISender sender, Guid reportId)
    {
        var Response = await sender.Send(new ReportGetTableConfigQuery(reportId));
        return TypedResults.Ok(Response);
    }
    [OpenApiOperation("", "واکشی اطلاعات گزارش")]
    public async Task<Ok<PaginatedList<object>>> GetQueryResult(ISender sender, Guid reportId,ReportGetResultQuery rgrq)
    {
        var Response = await sender.Send(new ReportGetResultQuery(reportId,rgrq.PageNumber,rgrq.PageSize));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "دریافت کوری گزارش")]
    public async Task<Ok<ReportGetQueryDTO>> GetQuery(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new ReportGetQueryQuery(Guid));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت گزارش جدید با دیزاینر")]
    public async Task<Created<Guid>> CreateFromDesigner(ISender sender, ReportCreateFromDesignerCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Report)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "نمایش کامل لیست گزارش ها")]
    public async Task<Ok<List<ReportFindAllDTO>>> ReportFindAll(ISender sender)
    {
        var result = await sender.Send(new ReportFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "نمایش صفحه بندی شده ی لیست گزارش ها")]
    public async Task<Ok<PaginatedList<ReportWithPaginationDTO>>> GetReportWithPagination(ISender sender,
        ReportWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "واکشی گزارش با کلید")]
    public async Task<Ok<ReportFindByIdDTO>> GetReportById(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new ReportFindByIdQuery(Guid));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت گزارش جدید")]
    public async Task<Created<Guid>> CreateReport(ISender sender, CreateReportCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Report)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "ویرایش گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateReport(ISender sender, UpdateReportCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation("", "حذف گزارش")]
    public async Task<NoContent> DeleteReport(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteReportCommand(Guid));

        return TypedResults.NoContent();
    }
}