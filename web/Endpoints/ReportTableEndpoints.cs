
using Application.Common.Models;
using Application.Core.ReportTable_core.Commands.CreateReportTable;
using Application.Core.ReportTable_core.Commands.UpdateReportTable;
using Application.Core.ReportTable_core.Commands.DeleteReportTable;
using Application.Core.ReportTable_core.Commands.ReportTableInsertRelations;
using Application.Core.ReportTable_core.Commands.ReportTableUpdateParentTableAlias;
using Application.Core.ReportTable_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class ReportTable : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(ReportTableFindAll,"FindAll")
            .MapGet(ReportTableFindByReport,"ReportTableFindByReport")
            .MapPost(GetReportTableWithPagination,"BindPaging")
            .MapPost(CreateReportTable)
            .MapPost(ReportTableInsertRelations,"ReportTableInsertRelations")
            .MapPut(UpdateReportTable)
            .MapPut(UpdateParentTableAlias,"UpdateParentTableAlias")
            .MapGet(GetReportTableById, "{Guid}")
            .MapDelete(DeleteReportTable, "{Guid}")
              ;
    }
    
    [OpenApiOperation( "","ثبت خودکار روابط")]
    public async Task<Created<Guid>> ReportTableInsertRelations(ISender sender, ReportTableInsertRelationsCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(ReportTable)}/{Guid}", Guid);
    }
    
    [OpenApiOperation( "","ویرایش عنوان جدول استفاده شده در کوری گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateParentTableAlias(ISender sender, ReportTableUpdateParentTableAliasCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","نمایش کامل لیست جدول استفاده شده در گزارش ها بر اساس کد گزارش")]
    public async Task<Ok<List<ReportTableFindByReportDTO>>> ReportTableFindByReport(ISender sender,Guid ReportGUID)
    {
        var result = await sender.Send(new ReportTableFindByReportQuery(ReportGUID));
        return TypedResults.Ok(result);
    }
    [OpenApiOperation( "","نمایش کامل لیست جدول استفاده شده در گزارش ها")]
    public async Task<Ok<List<ReportTableFindAllDTO>>> ReportTableFindAll(ISender sender)
    {
        var result = await sender.Send(new ReportTableFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست جدول استفاده شده در گزارش ها")]
    public async Task<Ok<PaginatedList<ReportTableWithPaginationDTO>>> GetReportTableWithPagination(ISender sender,  ReportTableWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی جدول استفاده شده در گزارش با کلید")]
    public async Task<Ok<ReportTableFindByIdDTO>> GetReportTableById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new ReportTableFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت جدول استفاده شده در گزارش جدید")]
    public async Task<Created<Guid>> CreateReportTable(ISender sender, CreateReportTableCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(ReportTable)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش جدول استفاده شده در گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateReportTable(ISender sender, UpdateReportTableCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف جدول استفاده شده در گزارش")]
    public async Task<NoContent> DeleteReportTable(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteReportTableCommand(Guid));

        return TypedResults.NoContent();
    }
}

