namespace Application.Core.ReportField_core.Commands.ReportFieldUpdateAllIsActive;

public record ReportFieldUpdateAllIsActiveCommand : IRequest, IMapFrom<ReportField>
{
    [PropConfig("گزارش")] public Guid ReportGUID { get; init; }

    [PropConfig("گزارش")] public Guid? ReportTableGUID { get; init; }

    [PropConfig("نمایش در گزارش")] public bool IsActive { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportFieldUpdateAllIsActiveCommand, ReportField>();
    }
}

public class ReportFieldUpdateAllIsActiveCommandHandler : IRequestHandler<ReportFieldUpdateAllIsActiveCommand>
{
    private ReportFieldService ReportFieldService;
    private DapperRepository DapperRepository;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportFieldUpdateAllIsActiveCommandHandler(ReportFieldService reportFieldService,
        DapperRepository dapperRepository, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        ReportFieldService = reportFieldService;
        DapperRepository = dapperRepository;
        this.policy = policy;
    }

    public async Task Handle(ReportFieldUpdateAllIsActiveCommand request, CancellationToken cancellationToken)
    {
        var role=policy.Role;
        var scope=ReportFieldService.Table.Where(f=>f.ReportGUID==request.ReportGUID &&
            (request.ReportTableGUID==null || request.ReportTableGUID==Guid.Empty ? f.ReportTableGUID==null : f.ReportTableGUID==request.ReportTableGUID));
        var allowed=policy.AllowedFields(role);
        var rows=await scope.Where(f=>allowed.Any(a=>a.GUID==f.FieldGUID)).ToListAsync(cancellationToken);
        foreach(var field in rows)field.IsActive=request.IsActive;
        await ReportFieldService.SaveChangesAsync(cancellationToken);
    }
}
