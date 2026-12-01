
using Application.Common.Models;
using Application.Core.Field_core.Commands.CreateField;
using Application.Core.Field_core.Commands.UpdateField;
using Application.Core.Field_core.Commands.DeleteField;
using Application.Core.Field_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class Field : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(FieldFindAll,"FindAll")
            .MapGet(FieldCmb,"Cmb")
            .MapPost(GetFieldWithPagination,"BindPaging")
            .MapPost(CreateField)
            .MapPut(UpdateField)
            .MapGet(GetFieldById, "{Guid}")
            .MapDelete(DeleteField, "{Guid}")
              ;
    }
[OpenApiOperation( "","   لیست انتخابی فیلد ها")]
    public async Task<Ok<List<FieldCmbDTO>>> FieldCmb(ISender sender)
    {
        var result = await sender.Send(new FieldCmbQuery());
        return TypedResults.Ok(result);
    }
    [OpenApiOperation( "","نمایش کامل لیست فیلد ها")]
    public async Task<Ok<List<FieldFindAllDTO>>> FieldFindAll(ISender sender)
    {
        var result = await sender.Send(new FieldFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست فیلد ها")]
    public async Task<Ok<PaginatedList<FieldWithPaginationDTO>>> GetFieldWithPagination(ISender sender,  FieldWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی فیلد با کلید")]
    public async Task<Ok<FieldFindByIdDTO>> GetFieldById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new FieldFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت فیلد جدید")]
    public async Task<Created<Guid>> CreateField(ISender sender, CreateFieldCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Field)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش فیلد")]
    public async Task<Results<NoContent, BadRequest>> UpdateField(ISender sender, UpdateFieldCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف فیلد")]
    public async Task<NoContent> DeleteField(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteFieldCommand(Guid));

        return TypedResults.NoContent();
    }
}

