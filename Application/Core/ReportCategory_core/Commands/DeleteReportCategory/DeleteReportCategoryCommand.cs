
namespace Application.Core.ReportCategory_core.Commands.DeleteReportCategory;

public record DeleteReportCategoryCommand(Guid GUID) : IRequest;

public class DeleteReportCategoryCommandHandler : IRequestHandler<DeleteReportCategoryCommand>
{
    private ReportCategoryService ReportCategoryService;

    public DeleteReportCategoryCommandHandler(ReportCategoryService ReportCategoryService)
    {
        this.ReportCategoryService = ReportCategoryService;
    }

    public async Task Handle(DeleteReportCategoryCommand request, CancellationToken cancellationToken)
    {
        var entity = await ReportCategoryService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        ReportCategoryService.Table.Remove(entity);

        await ReportCategoryService.SaveChangesAsync(cancellationToken);
    }

}

