using Application.Common.Models;
using Application.Core.TableRelation_core.Commands.CreateTableRelation;
using Application.Core.TableRelation_core.Commands.UpdateTableRelation;
using Application.Core.TableRelation_core.Commands.DeleteTableRelation;
using Application.Core.TableRelation_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;

public class TableRelation : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(TableRelationFindAll, "FindAll")
            .MapGet(TableRelationGetRelations, "TableRelationGetRelations")
            .MapPost(GetTableRelationWithPagination, "BindPaging")
            .MapPost(CreateTableRelation)
            .MapPut(UpdateTableRelation)
            .MapGet(GetTableRelationById, "{Guid}")
            .MapDelete(DeleteTableRelation, "{Guid}")
            ;
    }

    [OpenApiOperation("", "دریافت مسیر های ممکن")]
    public async Task<Ok<List<TableRelationGetRelationsDTO>>> TableRelationGetRelations(ISender sender, Guid ReportGUID,
        Guid TargetTableGUID)
    {
        var result = await sender.Send(new TableRelationGetRelationsQuery(ReportGUID, TargetTableGUID));
        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "نمایش کامل لیست جدول ها")]
    public async Task<Ok<List<TableRelationFindAllDTO>>> TableRelationFindAll(ISender sender)
    {
        var result = await sender.Send(new TableRelationFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "نمایش صفحه بندی شده ی لیست جدول ها")]
    public async Task<Ok<PaginatedList<TableRelationWithPaginationDTO>>> GetTableRelationWithPagination(ISender sender,
        TableRelationWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "واکشی جدول با کلید")]
    public async Task<Ok<TableRelationFindByIdDTO>> GetTableRelationById(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new TableRelationFindByIdQuery(Guid));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت جدول جدید")]
    public async Task<Created<Guid>> CreateTableRelation(ISender sender, CreateTableRelationCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(TableRelation)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "ویرایش جدول")]
    public async Task<Results<NoContent, BadRequest>> UpdateTableRelation(ISender sender,
        UpdateTableRelationCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation("", "حذف جدول")]
    public async Task<NoContent> DeleteTableRelation(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteTableRelationCommand(Guid));

        return TypedResults.NoContent();
    }
}