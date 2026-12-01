
using Application.Common.Models;
using Application.Core.ReportField_core.Commands.CreateReportField;
using Application.Core.ReportField_core.Commands.UpdateReportField;
using Application.Core.ReportField_core.Commands.DeleteReportField;
using Application.Core.ReportField_core.Commands.ReportFieldUpdateAllIsActive;
using Application.Core.ReportField_core.Commands.ReportFieldUpdateIsActive;
using Application.Core.ReportField_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class ReportField : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(ReportFieldFindAll,"FindAll")
            .MapGet(GetByTable,"GetByTable")
            .MapPost(GetReportFieldWithPagination,"BindPaging")
            .MapPost(CreateReportField)
            .MapPut(UpdateReportField)
            .MapPut(UpdateIsActive,"UpdateIsActive")
            .MapPut(UpdateAllIsActive,"UpdateAllIsActive")
            .MapGet(GetReportFieldById, "{Guid}")
            .MapDelete(DeleteReportField, "{Guid}")
              ;
    }
    
    [OpenApiOperation( "","ویرایش وضعیت نمایش  کل فیلد های  گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateAllIsActive(ISender sender, ReportFieldUpdateAllIsActiveCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }
    
    [OpenApiOperation( "","ویرایش وضعیت نمایش  فیلد  گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateIsActive(ISender sender, ReportFieldUpdateIsActiveCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }
    
    [OpenApiOperation( "","نمایش کامل لیست فیلد های گزارش بر اساس جدول")]
    public async Task<Ok<List<ReportFieldGetByTableDTO>>> GetByTable(ISender sender,Guid ReportGUID, Guid? ReportTableGUID)
    {
        var result = await sender.Send(new ReportFieldGetByTableQuery(ReportGUID,ReportTableGUID));
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش کامل لیست فیلد های گزارش ها")]
    public async Task<Ok<List<ReportFieldFindAllDTO>>> ReportFieldFindAll(ISender sender)
    {
        var result = await sender.Send(new ReportFieldFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست فیلد های گزارش ها")]
    public async Task<Ok<PaginatedList<ReportFieldWithPaginationDTO>>> GetReportFieldWithPagination(ISender sender,  ReportFieldWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی فیلد های گزارش با کلید")]
    public async Task<Ok<ReportFieldFindByIdDTO>> GetReportFieldById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new ReportFieldFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت فیلد های گزارش جدید")]
    public async Task<Created<Guid>> CreateReportField(ISender sender, CreateReportFieldCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(ReportField)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش فیلد های گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateReportField(ISender sender, UpdateReportFieldCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف فیلد های گزارش")]
    public async Task<NoContent> DeleteReportField(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteReportFieldCommand(Guid));

        return TypedResults.NoContent();
    }
}

