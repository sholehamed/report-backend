
using Application.Common.Models;
using Application.Core.SqlDatabase_core;
using Application.Core.SqlDatabase_core.Commands.CreateSqlDatabase;
using Application.Core.SqlDatabase_core.Commands.UpdateSqlDatabase;
using Application.Core.SqlDatabase_core.Commands.DeleteSqlDatabase;
using Application.Core.SqlDatabase_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class SqlDatabase : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(SqlDatabaseFindAll,"FindAll")
            .MapGet(SqlDatabaseCmb,"Cmb")
            .MapPost(GetSqlDatabaseWithPagination,"BindPaging")
            .MapPost(CreateSqlDatabase)
            .MapPut(UpdateSqlDatabase)
            .MapGet(GetSqlDatabaseById, "{Guid}")
            .MapDelete(DeleteSqlDatabase, "{Guid}")
            .MapGet(CustomConnectionAccess,"CustomConnection/Access")
            .MapGet(CustomConnectionRead,"CustomConnection/{catalogGuid}")
            .MapPut(CustomConnectionSave,"CustomConnection/{catalogGuid}")
            .MapPost(CustomConnectionTest,"CustomConnection/{catalogGuid}/Test")
              ;
    }
    // No password/ciphertext is serialized in any response. Request commands
    // use ISensitiveRequest so the generic MediatR behaviours never log them.
    public async Task<Ok<CatalogConnectionAccess>> CustomConnectionAccess(ISender sender,HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new CatalogConnectionAccessQuery(),ct));
    }
    public async Task<Ok<CatalogConnectionSettings>> CustomConnectionRead(ISender sender,HttpContext context,Guid catalogGuid,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new CatalogConnectionReadQuery(catalogGuid),ct));
    }
    public async Task<Ok<CatalogConnectionSettings>> CustomConnectionSave(ISender sender,HttpContext context,Guid catalogGuid,CatalogConnectionInput input,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new CatalogConnectionSaveCommand(catalogGuid,input),ct));
    }
    public async Task<Ok<CatalogConnectionTestResult>> CustomConnectionTest(ISender sender,HttpContext context,Guid catalogGuid,CatalogConnectionInput input,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new CatalogConnectionTestCommand(catalogGuid,input),ct));
    }

[OpenApiOperation( "","   لیست انتخابی دیتابیس ها")]
    public async Task<Ok<List<SqlDatabaseCmbDTO>>> SqlDatabaseCmb(ISender sender)
    {
        var result = await sender.Send(new SqlDatabaseCmbQuery());
        return TypedResults.Ok(result);
    }
    [OpenApiOperation( "","نمایش کامل لیست دیتابیس ها")]
    public async Task<Ok<List<SqlDatabaseFindAllDTO>>> SqlDatabaseFindAll(ISender sender)
    {
        var result = await sender.Send(new SqlDatabaseFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست دیتابیس ها")]
    public async Task<Ok<PaginatedList<SqlDatabaseWithPaginationDTO>>> GetSqlDatabaseWithPagination(ISender sender,  SqlDatabaseWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی دیتابیس با کلید")]
    public async Task<Ok<SqlDatabaseFindByIdDTO>> GetSqlDatabaseById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new SqlDatabaseFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت دیتابیس جدید")]
    public async Task<Created<Guid>> CreateSqlDatabase(ISender sender, CreateSqlDatabaseCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(SqlDatabase)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش دیتابیس")]
    public async Task<Results<NoContent, BadRequest>> UpdateSqlDatabase(ISender sender, UpdateSqlDatabaseCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف دیتابیس")]
    public async Task<NoContent> DeleteSqlDatabase(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteSqlDatabaseCommand(Guid));

        return TypedResults.NoContent();
    }
}

