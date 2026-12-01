
using Application.Common.Models;

namespace Application.Core.ReportCategory_core.Queries;

public record ReportCategoryWithPaginationQuery : PageFilter<ReportCategory, ReportCategoryWithPaginationDTO>
{

}

public record ReportCategoryWithPaginationDTO : IMapFrom<ReportCategory>
{

    [PropConfig("دسته بندی والد")]
    public Guid? ParentGuid { get; init; }

    [PropConfig("عنوان")]
    public string Title { get; init; }

    [PropConfig("ترتیب")]
    public int? SortOrder { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportCategory, ReportCategoryWithPaginationDTO>();
    }
}

public class
    ReportCategoryWithPaginationQueryHandler : IRequestHandler<ReportCategoryWithPaginationQuery,
    PaginatedList<ReportCategoryWithPaginationDTO>>
{
    private ReportCategoryService ReportCategoryService;
    public ReportCategoryWithPaginationQueryHandler(ReportCategoryService ReportCategoryService)
    {
        this.ReportCategoryService = ReportCategoryService;
    }

    public async Task<PaginatedList<ReportCategoryWithPaginationDTO>> Handle(ReportCategoryWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ReportCategory> queryable = ReportCategoryService.Table;
        return await request.ToPaging( queryable,ReportCategoryService.mapper);
    }
}

