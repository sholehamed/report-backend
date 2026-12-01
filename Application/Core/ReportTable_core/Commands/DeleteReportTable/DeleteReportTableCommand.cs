
namespace Application.Core.ReportTable_core.Commands.DeleteReportTable;

public record DeleteReportTableCommand(Guid GUID) : IRequest;

public class DeleteReportTableCommandHandler : IRequestHandler<DeleteReportTableCommand>
{
    private ReportTableService ReportTableService;

    public DeleteReportTableCommandHandler(ReportTableService ReportTableService)
    {
        this.ReportTableService = ReportTableService;
    }

    public async Task Handle(DeleteReportTableCommand request, CancellationToken cancellationToken)
    {
        var entity = await ReportTableService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        ReportTableService.Table.Remove(entity);

        await ReportTableService.SaveChangesAsync(cancellationToken);
    }

}

