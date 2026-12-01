
namespace Application.Core.ReportField_core.Commands.ReportFieldUpdateIsActive;

public record ReportFieldUpdateIsActiveCommand : IRequest, IMapFrom<ReportField>
{
 
   [PropConfig("نمایش در گزارش")]
   public bool IsActive { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportFieldUpdateIsActiveCommand, ReportField>();
    }
}

public class ReportFieldUpdateIsActiveCommandHandler : IRequestHandler<ReportFieldUpdateIsActiveCommand>
{
    private ReportFieldService ReportFieldService;

    public ReportFieldUpdateIsActiveCommandHandler(ReportFieldService ReportFieldService)
    {
        this.ReportFieldService = ReportFieldService;
    }

    public async Task Handle(ReportFieldUpdateIsActiveCommand request, CancellationToken cancellationToken)
    {
        ReportField? OldEntity = await ReportFieldService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        ReportFieldService.mapper.Map(request, OldEntity);
        
        await ReportFieldService.SaveChangesAsync(cancellationToken);
    }
}

