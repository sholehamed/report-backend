using Application.Common.Models;
using Application.Common.Utility.Security;

namespace Application.Core.Report_core.Queries;

public record ReportGetResultQuery : IRequest<PaginatedList<object>>
{

    public Guid ReportGuid { get; set; }
    public int PageNumber { get; init; } = 1;
    public int PageSize { get; init; } = 10;

    public ReportGetResultQuery(Guid ReportGuid,int PageNumber,int PageSize)
    {
        this.ReportGuid = ReportGuid;
        this.PageNumber = PageNumber;
        this.PageSize = PageSize;
    }
    public ReportGetResultQuery()
    {

    }
}



public class
    ReportGetResultHandler : IRequestHandler<ReportGetResultQuery, PaginatedList<object>>
{
    private readonly DapperRepository dapperRepository;
    private readonly AuthService authService;
    private readonly IMediator mediator;
    private readonly Application.Repository.ExternalService externalService;

    public ReportGetResultHandler(DapperRepository dapperRepository, AuthService authService, IMediator mediator, Application.Repository.ExternalService externalService)
    {
        this.dapperRepository = dapperRepository;
        this.authService = authService;
        this.mediator = mediator;
        this.externalService = externalService;
    }

    public async Task<PaginatedList<object>> Handle(ReportGetResultQuery request,
        CancellationToken cancellationToken)
    {
        if (request.PageNumber < 1 || request.PageSize < 1)
            throw new Application.Common.Exceptions.ServiceExeption("شماره صفحه و تعداد رکورد باید بیشتر از صفر باشد.");

        var userId = authService.GetUserGUID();
        var username = authService.GetUsernameFromToken().Replace("Username:", "").Trim();
        var res = await mediator.Send(new ReportGetQueryQuery(request.ReportGuid), cancellationToken);
        var parameters = new List<DapperParam>
        {
            new("UserGUID", userId),
            new("Username", username),
            new("reportOffset", ReportPagingSql.Offset(request.PageNumber, request.PageSize)),
            new("reportPageSize", request.PageSize)
        };

        parameters.AddRange(res.Parameters);
        if (res.RequiresOrgLocation)
            parameters.Add(new DapperParam("CurrentOrgLocationGUID",await externalService.GetCurrentOrgLocation()));

        var (count, rows) = await dapperRepository.GetReportPageAsync(
            ReportPagingSql.BuildBatch(res.Query), parameters, cancellationToken);

        return new PaginatedList<object>(rows, count, request.PageNumber, request.PageSize);
    }
}
