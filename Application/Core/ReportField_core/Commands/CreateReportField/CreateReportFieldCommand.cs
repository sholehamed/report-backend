
namespace Application.Core.ReportField_core.Commands.CreateReportField;

public record CreateReportFieldCommand : IRequest<Guid>, IMapFrom<ReportField>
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


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateReportFieldCommand, ReportField>();
    }
}

public class CreateReportFieldCommandHandler : IRequestHandler<CreateReportFieldCommand, Guid>
{
    private ReportFieldService ReportFieldService;
    public CreateReportFieldCommandHandler(ReportFieldService  ReportFieldService)
    {
        this.ReportFieldService  = ReportFieldService;
    }

    public async Task<Guid> Handle(CreateReportFieldCommand request, CancellationToken cancellationToken)
    {
        ReportField entity = ReportFieldService.mapper.Map<ReportField>(request);

        ReportFieldService.Table.Add(entity);

        await ReportFieldService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


