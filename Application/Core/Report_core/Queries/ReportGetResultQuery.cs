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
    private ReportService ReportService;

    public ReportGetResultHandler(DapperRepository dapperRepository, AuthService authService, IMediator mediator)
    {
        this.dapperRepository = dapperRepository;
        this.authService = authService;
        this.mediator = mediator;
    }

    public async Task<PaginatedList<object>> Handle(ReportGetResultQuery request,
        CancellationToken cancellationToken)
    {
        //var userId = Guid.Parse("3E911D55-16EE-4EF6-A02E-96022C33B46B");
        var userId = authService.GetUserGUID();
        var username = authService.GetUsernameFromToken().Replace("Username:","").Trim();
        var res = await mediator.Send(new ReportGetQueryQuery(request.ReportGuid));
        var count_parameters = new List<DapperParam>();
        count_parameters.Add(new DapperParam("@UserGUID", userId));
        count_parameters.Add(new DapperParam("@Username", username));
       
        var c = await dapperRepository.GetAllAsync<object>(res.Query,count_parameters);

        string query = $"select ROW_NUMBER() over(order by(select null)) as rn,* from(";
        query += res.Query;
        query += ")d order by rn offset(@pageNumber -1)*@pageSize rows fetch next @pageSize rows only;";
        var parameters = new List<DapperParam>();
        parameters.Add(new DapperParam("@UserGUID", userId));
        parameters.Add(new DapperParam("@Username", username));
        parameters.Add(new DapperParam("@pageNumber", request.PageNumber));
        parameters.Add(new DapperParam("@pageSize", request.PageSize));

        var result = await dapperRepository.GetAllAsync<object>(query, parameters);
        return new PaginatedList<object>(result.ToList(),c.Count(),request.PageSize,request.PageSize);
    }


}