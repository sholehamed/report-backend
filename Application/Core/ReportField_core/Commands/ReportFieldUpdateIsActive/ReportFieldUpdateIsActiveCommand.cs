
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
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportFieldUpdateIsActiveCommandHandler(ReportFieldService ReportFieldService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.ReportFieldService = ReportFieldService;
        this.policy = policy;
    }

    public async Task Handle(ReportFieldUpdateIsActiveCommand request, CancellationToken cancellationToken)
    {
        ReportField? OldEntity = await ReportFieldService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        if(request.IsActive) await policy.RequireField(OldEntity!.FieldGUID,cancellationToken);
        ReportFieldService.mapper.Map(request, OldEntity);
        
        await ReportFieldService.SaveChangesAsync(cancellationToken);
    }
}

