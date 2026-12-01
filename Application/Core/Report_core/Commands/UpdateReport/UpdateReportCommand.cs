
namespace Application.Core.Report_core.Commands.UpdateReport;

public record UpdateReportCommand : IRequest, IMapFrom<Report>
{
 
   [PropConfig("عنوان")]
   public string Name { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateReportCommand, Report>();
    }
}

public class UpdateReportCommandHandler : IRequestHandler<UpdateReportCommand>
{
    private ReportService ReportService;

    public UpdateReportCommandHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task Handle(UpdateReportCommand request, CancellationToken cancellationToken)
    {
        Report? OldEntity = await ReportService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        ReportService.mapper.Map(request, OldEntity);
        
        await ReportService.SaveChangesAsync(cancellationToken);
    }
}

