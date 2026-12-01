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

    public ReportFieldUpdateAllIsActiveCommandHandler(ReportFieldService reportFieldService,
        DapperRepository dapperRepository)
    {
        ReportFieldService = reportFieldService;
        DapperRepository = dapperRepository;
    }

    public async Task Handle(ReportFieldUpdateAllIsActiveCommand request, CancellationToken cancellationToken)
    {
        await DapperRepository.Exec(@"
update ReportField
set IsActive=@IsActive
 from ReportField
where ReportField.ReportGUID=@ReportGUID and 
((@ReportTableGUID='00000000-0000-0000-0000-000000000000' and ReportField.ReportTableGUID is null) or (ReportField.ReportTableGUID=@ReportTableGUID))
",
            new List<DapperParam>()
            {
                new DapperParam() { Name = "ReportGUID", Value = request.ReportGUID },
                new DapperParam() { Name = "ReportTableGUID", Value = request.ReportTableGUID },
                new DapperParam() { Name = "IsActive", Value = request.IsActive }
            });
    }
}