
using Application.Common.Models;

namespace Application.Core.Report_core.Queries;

public record ReportWithPaginationQuery : PageFilter<Report, ReportWithPaginationDTO>
{

}

public record ReportWithPaginationDTO : IMapFrom<Report>
{

    [PropConfig("عنوان")]
    public string Name { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportWithPaginationDTO>();
    }
}

public class
    ReportWithPaginationQueryHandler : IRequestHandler<ReportWithPaginationQuery,
    PaginatedList<ReportWithPaginationDTO>>
{
    private ReportService ReportService;
    public ReportWithPaginationQueryHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task<PaginatedList<ReportWithPaginationDTO>> Handle(ReportWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<Report> queryable = ReportService.Table;
        return await request.ToPaging( queryable,ReportService.mapper);
    }
}

