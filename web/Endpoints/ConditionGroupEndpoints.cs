using Application.Common.Models;
using Application.Core.ConditionGroup_core.Commands.CreateConditionGroup;
using Application.Core.ConditionGroup_core.Commands.UpdateConditionGroup;
using Application.Core.ConditionGroup_core.Commands.DeleteConditionGroup;
using Application.Core.ConditionGroup_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;

public class ConditionGroup : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(ConditionGroupFindAll, "FindAll")
            .MapGet(ConditionGroupFindByReport, "ConditionGroupFindByReport")
            .MapPost(GetConditionGroupWithPagination, "BindPaging")
            .MapPost(CreateConditionGroup)
            .MapPut(UpdateConditionGroup)
            .MapGet(GetConditionGroupById, "{Guid}")
            .MapDelete(DeleteConditionGroup, "{Guid}")
            ;
    }

    [OpenApiOperation("", "نمایش کامل لیست گروه شرط ها")]
    public async Task<Ok<List<ConditionGroupFindByReportDTO>>> ConditionGroupFindByReport(ISender sender,
        Guid ReportGUID)
    {
        var result = await sender.Send(new ConditionGroupFindByReportQuery(ReportGUID));
        return TypedResults.Ok(result);
    }


    [OpenApiOperation("", "نمایش کامل لیست گروه شرط ها")]
    public async Task<Ok<List<ConditionGroupFindAllDTO>>> ConditionGroupFindAll(ISender sender)
    {
        var result = await sender.Send(new ConditionGroupFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "نمایش صفحه بندی شده ی لیست گروه شرط ها")]
    public async Task<Ok<PaginatedList<ConditionGroupWithPaginationDTO>>> GetConditionGroupWithPagination(
        ISender sender, ConditionGroupWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "واکشی گروه شرط با کلید")]
    public async Task<Ok<ConditionGroupFindByIdDTO>> GetConditionGroupById(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new ConditionGroupFindByIdQuery(Guid));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت گروه شرط جدید")]
    public async Task<Created<Guid>> CreateConditionGroup(ISender sender, CreateConditionGroupCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(ConditionGroup)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "ویرایش گروه شرط")]
    public async Task<Results<NoContent, BadRequest>> UpdateConditionGroup(ISender sender,
        UpdateConditionGroupCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation("", "حذف گروه شرط")]
    public async Task<NoContent> DeleteConditionGroup(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteConditionGroupCommand(Guid));

        return TypedResults.NoContent();
    }
}