
namespace Application.Core.ReportField_core.Commands.UpdateReportField;

public record UpdateReportFieldCommand : IRequest, IMapFrom<ReportField>
{
 
   [PropConfig("گزارش")]
   public Guid ReportGUID { get; init; }
 
   [PropConfig("گزارش")]
   public Guid? ReportTableGUID { get; init; }
 
   [PropConfig("فیلد")]
   public Guid FieldGUID { get; init; }
 
   [PropConfig("ترتیب نمایش")]
   public int Gorder { get; init; }
 
   [PropConfig("نمایش در گزارش")]
   public bool IsActive { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateReportFieldCommand, ReportField>();
    }
}

public class UpdateReportFieldCommandHandler : IRequestHandler<UpdateReportFieldCommand>
{
    private ReportFieldService ReportFieldService;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public UpdateReportFieldCommandHandler(ReportFieldService ReportFieldService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.ReportFieldService = ReportFieldService;
        this.policy = policy;
    }

    public async Task Handle(UpdateReportFieldCommand request, CancellationToken cancellationToken)
    {
        ReportField? OldEntity = await ReportFieldService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        await policy.RequireField(request.FieldGUID,cancellationToken);
        ReportFieldService.mapper.Map(request, OldEntity);
        
        await ReportFieldService.SaveChangesAsync(cancellationToken);
    }
}

