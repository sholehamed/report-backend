

namespace Application.Core.Report_core.Queries;

public record ReportFindAllQuery : IRequest<List<ReportFindAllDTO>>
{

}

public record ReportFindAllDTO : IMapFrom<Report>
{

    [PropConfig("عنوان")]
    public string Name { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportFindAllDTO>();
    }
}

public class
    ReportFindAllQueryHandler : IRequestHandler<ReportFindAllQuery,
    List<ReportFindAllDTO>>
{
    private ReportService ReportService;
    public ReportFindAllQueryHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task<List<ReportFindAllDTO>> Handle(ReportFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await ReportService.Table.AsNoTracking()
            .ProjectTo<ReportFindAllDTO>(ReportService.mapper.ConfigurationProvider).ToListAsync();
    }
}



