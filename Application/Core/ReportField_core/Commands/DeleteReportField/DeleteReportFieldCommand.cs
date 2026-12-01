
namespace Application.Core.ReportField_core.Commands.DeleteReportField;

public record DeleteReportFieldCommand(Guid GUID) : IRequest;

public class DeleteReportFieldCommandHandler : IRequestHandler<DeleteReportFieldCommand>
{
    private ReportFieldService ReportFieldService;

    public DeleteReportFieldCommandHandler(ReportFieldService ReportFieldService)
    {
        this.ReportFieldService = ReportFieldService;
    }

    public async Task Handle(DeleteReportFieldCommand request, CancellationToken cancellationToken)
    {
        var entity = await ReportFieldService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        ReportFieldService.Table.Remove(entity);

        await ReportFieldService.SaveChangesAsync(cancellationToken);
    }

}

