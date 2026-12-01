namespace Application.Core.Report_core.Queries;

public record ReportGetTableConfigQuery(Guid reportId) : IRequest<ICollection<TableConfig>>;

public record TableConfig
{
    [PropConfig("Name")]
    public string Name { get; set; }
    [PropConfig("PersianName")]
    public string PersianName { get; set; }
    [PropConfig("FilterTypeBy")]
    public int FilterTypeBy { get; set; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportGetQueryDTO>();
    }
}

public class
    ReportGetTableConfigHandler : IRequestHandler<ReportGetTableConfigQuery,ICollection< TableConfig>>
{
    private readonly DapperRepository dapper;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportGetTableConfigHandler(DapperRepository dapper, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.dapper = dapper;
        this.policy = policy;
    }

    public async Task<ICollection<TableConfig>> Handle(ReportGetTableConfigQuery request,
        CancellationToken cancellationToken)
    {
        await policy.ValidateReport(request.reportId,cancellationToken);
        string cmd = "GetTableConfig";
        List<DapperParam> dapperParams = new List<DapperParam>();
        dapperParams.Add(new DapperParam("@reportId", request.reportId));
        var res = await dapper.GetAllAsync<TableConfig>(cmd, dapperParams, System.Data.CommandType.StoredProcedure);
        return res.ToList();
    }





}