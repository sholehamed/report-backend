
namespace Application.Core.ReportCategory_core.Queries;

public record ReportCategoryFindByIdQuery(Guid GUID) : IRequest<ReportCategoryFindByIdDTO>;

public record ReportCategoryFindByIdDTO : IMapFrom<ReportCategory>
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
        profile.CreateMap<ReportCategory, ReportCategoryFindByIdDTO>();
    }
}

public class
    ReportCategoryFindByIdQueryHandler : IRequestHandler<ReportCategoryFindByIdQuery, ReportCategoryFindByIdDTO>
{
    private ReportCategoryService ReportCategoryService;

    public ReportCategoryFindByIdQueryHandler(ReportCategoryService ReportCategoryService)
    {
        this.ReportCategoryService = ReportCategoryService;
    }

    public async Task<ReportCategoryFindByIdDTO> Handle(ReportCategoryFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        ReportCategoryFindByIdDTO? Data = ReportCategoryService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<ReportCategoryFindByIdDTO>(ReportCategoryService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

