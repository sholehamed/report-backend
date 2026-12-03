using Application.Common.Exceptions;

namespace Application.Core.Report_core.Commands.ReportCreateFromDesigner;

public record ReportCreateFromDesignerCommand : IRequest<Guid>, IMapFrom<Report>
{
    [PropConfig("عنوان")] public string Name { get; init; }
    [PropConfig("کلید جدول فرزند")] public Guid ChildTableGUID { get; init; }
    [PropConfig("کد گزارش")] public Guid? ReportGUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportCreateFromDesignerCommand, Report>();
    }
}

public class ReportCreateFromDesignerCommandHandler : IRequestHandler<ReportCreateFromDesignerCommand, Guid>
{
    private ReportService ReportService;
    private ReportFieldService ReportFieldService;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportCreateFromDesignerCommandHandler(ReportService reportService, ReportFieldService reportFieldService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        ReportService = reportService;
        ReportFieldService = reportFieldService;
        this.policy = policy;
    }

    public async Task<Guid> Handle(ReportCreateFromDesignerCommand request, CancellationToken cancellationToken)
    {
        Guid ReportGUID = Guid.Empty;
        if (request.ReportGUID.HasValue == false)
        {
            await policy.RequireSource(request.ChildTableGUID,cancellationToken);
            Report entity = ReportService.mapper.Map<Report>(request);
            entity.TargetTableGUID = request.ChildTableGUID;
            entity.OutputColumnsJson = "[]"; // A new design starts without selected output columns.
            ReportService.Table.Add(entity);
            ReportGUID = entity.GUID;

            await ReportService.SaveChangesAsync(cancellationToken);
            await ReportFieldService.AutoInsertFields(ReportGUID, selectByDefault: false);
        }

        return ReportGUID;
    }
}