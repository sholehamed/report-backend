
namespace Application.Core.Report_core.Commands.CreateReport;

public record CreateReportCommand : IRequest<Guid>, IMapFrom<Report>
{
     
   [PropConfig("عنوان")]
   public string Name { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateReportCommand, Report>();
    }
}

public class CreateReportCommandHandler : IRequestHandler<CreateReportCommand, Guid>
{
    private ReportService ReportService;
    public CreateReportCommandHandler(ReportService  ReportService)
    {
        this.ReportService  = ReportService;
    }

    public async Task<Guid> Handle(CreateReportCommand request, CancellationToken cancellationToken)
    {
        Report entity = ReportService.mapper.Map<Report>(request);

        ReportService.Table.Add(entity);

        await ReportService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


