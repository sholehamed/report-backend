
namespace Application.Core.ReportCategory_core.Commands.UpdateReportCategory;

public record UpdateReportCategoryCommand : IRequest, IMapFrom<ReportCategory>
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
        profile.CreateMap<UpdateReportCategoryCommand, ReportCategory>();
    }
}

public class UpdateReportCategoryCommandHandler : IRequestHandler<UpdateReportCategoryCommand>
{
    private ReportCategoryService ReportCategoryService;

    public UpdateReportCategoryCommandHandler(ReportCategoryService ReportCategoryService)
    {
        this.ReportCategoryService = ReportCategoryService;
    }

    public async Task Handle(UpdateReportCategoryCommand request, CancellationToken cancellationToken)
    {
        ReportCategory? OldEntity = await ReportCategoryService.Table
            .FirstOrDefaultAsync(x=>x.GUID==request.GUID && !x.IsDelete,cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        await Application.Core.ReportCategory_core.Commands.CategoryHierarchy.ValidateAsync(ReportCategoryService.db,request.GUID,request.ParentGuid,cancellationToken);
        ReportCategoryService.mapper.Map(request, OldEntity);
        OldEntity.Title = OldEntity.Title.Trim();
        
        await ReportCategoryService.SaveChangesAsync(cancellationToken);
    }
}

