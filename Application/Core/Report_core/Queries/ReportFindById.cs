
namespace Application.Core.Report_core.Queries;

public record ReportFindByIdQuery(Guid GUID) : IRequest<ReportFindByIdDTO>;

public record ReportFindByIdDTO : IMapFrom<Report>
{
    
    [PropConfig("عنوان")]
    public string Name { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportFindByIdDTO>();
    }
}

public class
    ReportFindByIdQueryHandler : IRequestHandler<ReportFindByIdQuery, ReportFindByIdDTO>
{
    private ReportService ReportService;

    public ReportFindByIdQueryHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task<ReportFindByIdDTO> Handle(ReportFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        ReportFindByIdDTO? Data = ReportService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<ReportFindByIdDTO>(ReportService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

