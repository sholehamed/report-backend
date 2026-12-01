
using Application.Common.Models;
using Application.Core.ReportCategory_core.Commands.CreateReportCategory;
using Application.Core.ReportCategory_core.Commands.UpdateReportCategory;
using Application.Core.ReportCategory_core.Commands.DeleteReportCategory;
using Application.Core.ReportCategory_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;
public class ReportCategory : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this)
            //.RequireAuthorization()
            .MapGet(ReportCategoryFindAll,"FindAll")
            .MapPost(GetReportCategoryWithPagination,"BindPaging")
            .MapPost(CreateReportCategory)
            .MapPut(UpdateReportCategory)
            .MapGet(GetReportCategoryById, "{Guid}")
            .MapDelete(DeleteReportCategory, "{Guid}")
              ;
    }

    [OpenApiOperation( "","نمایش کامل لیست دسته بندی گزارش ها")]
    public async Task<Ok<List<ReportCategoryFindAllDTO>>> ReportCategoryFindAll(ISender sender)
    {
        var result = await sender.Send(new ReportCategoryFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","نمایش صفحه بندی شده ی لیست دسته بندی گزارش ها")]
    public async Task<Ok<PaginatedList<ReportCategoryWithPaginationDTO>>> GetReportCategoryWithPagination(ISender sender,  ReportCategoryWithPaginationQuery query)
    {
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation( "","واکشی دسته بندی گزارش با کلید")]
    public async Task<Ok<ReportCategoryFindByIdDTO>> GetReportCategoryById(ISender sender, Guid Guid)
    {
       var Response=  await sender.Send(new ReportCategoryFindByIdQuery(Guid));
       return TypedResults.Ok(Response);
    }

    [OpenApiOperation( "","ثبت دسته بندی گزارش جدید")]
    public async Task<Created<Guid>> CreateReportCategory(ISender sender, CreateReportCategoryCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(ReportCategory)}/{Guid}", Guid);
    }

    [OpenApiOperation( "","ویرایش دسته بندی گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateReportCategory(ISender sender, UpdateReportCategoryCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation( "","حذف دسته بندی گزارش")]
    public async Task<NoContent> DeleteReportCategory(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteReportCategoryCommand(Guid));

        return TypedResults.NoContent();
    }
}

