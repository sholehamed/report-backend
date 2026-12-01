
namespace Application.Core.Report_core.Commands.DeleteReport;

public record DeleteReportCommand(Guid GUID) : IRequest;

public class DeleteReportCommandHandler : IRequestHandler<DeleteReportCommand>
{
    private ReportService ReportService;

    public DeleteReportCommandHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task Handle(DeleteReportCommand request, CancellationToken cancellationToken)
    {
        var entity = await ReportService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        ReportService.Table.Remove(entity);

        await ReportService.SaveChangesAsync(cancellationToken);
    }

}

