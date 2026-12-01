
using Application.Common.Models;
using Application.Core.Operator_core.Commands.CreateOperator;
using Application.Core.Operator_core.Commands.UpdateOperator;
using Application.Core.Operator_core.Commands.DeleteOperator;
using Application.Core.Operator_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class Operator : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(OperatorFindAll,"FindAll")
            .MapPost(GetOperatorWithPagination,"BindPaging")
            .MapPost(CreateOperator)
            .MapPut(UpdateOperator)
            .MapGet(GetOperatorById, "{Guid}")
            .MapDelete(DeleteOperator, "{Guid}")
              ;
    }

    [OpenApiOperation( "","نمایش کامل لیست نوع مقایسه ها")]
    public async Task<Ok<List<OperatorFindAllDTO>>> OperatorFindAll(ISender sender)
    {
        var result = await sender.Send(new OperatorFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست نوع مقایسه ها")]
    public async Task<Ok<PaginatedList<OperatorWithPaginationDTO>>> GetOperatorWithPagination(ISender sender,  OperatorWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی نوع مقایسه با کلید")]
    public async Task<Ok<OperatorFindByIdDTO>> GetOperatorById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new OperatorFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت نوع مقایسه جدید")]
    public async Task<Created<Guid>> CreateOperator(ISender sender, CreateOperatorCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Operator)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش نوع مقایسه")]
    public async Task<Results<NoContent, BadRequest>> UpdateOperator(ISender sender, UpdateOperatorCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف نوع مقایسه")]
    public async Task<NoContent> DeleteOperator(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteOperatorCommand(Guid));

        return TypedResults.NoContent();
    }
}

