
namespace Application.Core.ReportCategory_core.Commands.CreateReportCategory;

public record CreateReportCategoryCommand : IRequest<Guid>, IMapFrom<ReportCategory>
{
     
   [PropConfig("دسته بندی والد")]
   public Guid? ParentGuid { get; init; }
    
   [PropConfig("عنوان")]
   public string Title { get; init; }
    
   [PropConfig("ترتیب")]
   public int? SortOrder { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateReportCategoryCommand, ReportCategory>();
    }
}

public class CreateReportCategoryCommandHandler : IRequestHandler<CreateReportCategoryCommand, Guid>
{
    private ReportCategoryService ReportCategoryService;
    public CreateReportCategoryCommandHandler(ReportCategoryService  ReportCategoryService)
    {
        this.ReportCategoryService  = ReportCategoryService;
    }

    public async Task<Guid> Handle(CreateReportCategoryCommand request, CancellationToken cancellationToken)
    {
        ReportCategory entity = ReportCategoryService.mapper.Map<ReportCategory>(request);

        ReportCategoryService.Table.Add(entity);

       

        await ReportCategoryService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


