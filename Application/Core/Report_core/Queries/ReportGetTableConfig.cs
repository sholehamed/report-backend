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
    public Guid OutputGuid { get; set; }
    public bool IsNumeric { get; set; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportGetQueryDTO>();
    }
}

public class ReportGetTableConfigHandler(ISender sender) : IRequestHandler<ReportGetTableConfigQuery,ICollection<TableConfig>>
{
    public async Task<ICollection<TableConfig>> Handle(ReportGetTableConfigQuery request,CancellationToken cancellationToken)
    {
        var compiled=await sender.Send(new ReportGetQueryQuery(request.reportId),cancellationToken);
        return compiled.Columns;
    }
}
