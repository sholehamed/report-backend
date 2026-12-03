
using Application.Common.Models;
using Application.Core.Table_core.Commands.CreateTable;
using Application.Core.Table_core.Commands.UpdateTable;
using Application.Core.Table_core.Commands.DeleteTable;
using Application.Core.Table_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;
using Microsoft.AspNetCore.Mvc;

namespace Web.Endpoints;
public class Table : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
 //.RequireAuthorization()
            .MapGet(TableFindAll, "FindAll/{SqlDatabaseGUID}").MapGet(DesignerSources,"DesignerSources/{SqlDatabaseGUID:guid}").MapGet(TableCmb, "Cmb")
            .MapPost(GetTableWithPagination,"BindPaging")
            .MapPost(CreateTable)
            .MapPut(UpdateTable)
            .MapGet(GetTableById, "{Guid}")
            .MapDelete(DeleteTable, "{Guid}")
              ;
        // Register once at the canonical Report URL, regardless of the shared MapGroup prefix.
        app.MapGet("/Report/Table/InspectSource", InspectSource).WithTags("Table");
    }

    public async Task<Ok<Application.Core.Report_core.Queries.SqlSourceInfo>> InspectSource(ISender sender, Guid sqlDatabaseGUID, string schema, string name, CancellationToken ct, Guid? tableGuid = null)
        => TypedResults.Ok(await sender.Send(new InspectSourceQuery(sqlDatabaseGUID,schema,name,tableGuid),ct));
[OpenApiOperation( "","   لیست انتخابی جدول ها")]
    public async Task<Ok<List<TableCmbDTO>>> TableCmb(ISender sender,[FromQuery]Guid SqlDatabaseGUID)
    {
        var result = await sender.Send(new TableCmbQuery(SqlDatabaseGUID));
        return TypedResults.Ok(result);
    }
    [OpenApiOperation( "","نمایش کامل لیست جدول ها")]
    public async Task<Ok<List<TableFindAllDTO>>> DesignerSources(ISender sender, Guid SqlDatabaseGUID, CancellationToken ct)
        => TypedResults.Ok(await sender.Send(new TableFindAllQuery(SqlDatabaseGUID,true),ct));

    public async Task<Ok<List<TableFindAllDTO>>> TableFindAll(ISender sender,Guid SqlDatabaseGUID)
    {
        var result = await sender.Send(new TableFindAllQuery(SqlDatabaseGUID));
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست جدول ها")]
    public async Task<Ok<PaginatedList<TableWithPaginationDTO>>> GetTableWithPagination(ISender sender,  TableWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی جدول با کلید")]
    public async Task<Ok<TableFindByIdDTO>> GetTableById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new TableFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت جدول جدید")]
    public async Task<Created<Guid>> CreateTable(ISender sender, CreateTableCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Table)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش جدول")]
    public async Task<Results<NoContent, BadRequest>> UpdateTable(ISender sender, UpdateTableCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف جدول")]
    public async Task<NoContent> DeleteTable(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteTableCommand(Guid));

        return TypedResults.NoContent();
    }
}

