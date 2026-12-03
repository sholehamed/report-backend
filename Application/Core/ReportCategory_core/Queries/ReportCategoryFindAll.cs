

namespace Application.Core.ReportCategory_core.Queries;

public record ReportCategoryFindAllQuery : IRequest<List<ReportCategoryFindAllDTO>>
{

}

public record ReportCategoryFindAllDTO : IMapFrom<ReportCategory>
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
        profile.CreateMap<ReportCategory, ReportCategoryFindAllDTO>();
    }
}

public class
    ReportCategoryFindAllQueryHandler : IRequestHandler<ReportCategoryFindAllQuery,
    List<ReportCategoryFindAllDTO>>
{
    private ReportCategoryService ReportCategoryService;
    public ReportCategoryFindAllQueryHandler(ReportCategoryService ReportCategoryService)
    {
        this.ReportCategoryService = ReportCategoryService;
    }

    public async Task<List<ReportCategoryFindAllDTO>> Handle(ReportCategoryFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await ReportCategoryService.Table.AsNoTracking().Where(x => !x.IsDelete).OrderBy(x=>x.SortOrder).ThenBy(x=>x.Title)
            .ProjectTo<ReportCategoryFindAllDTO>(ReportCategoryService.mapper.ConfigurationProvider).ToListAsync();
    }
}



