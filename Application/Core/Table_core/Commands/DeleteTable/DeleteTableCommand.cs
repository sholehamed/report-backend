
namespace Application.Core.Table_core.Commands.DeleteTable;

public record DeleteTableCommand(Guid GUID) : IRequest;

public class DeleteTableCommandHandler : IRequestHandler<DeleteTableCommand>
{
    private TableService TableService;

    public DeleteTableCommandHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task Handle(DeleteTableCommand request, CancellationToken cancellationToken)
    {
        var entity = await TableService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        TableService.Table.Remove(entity);

        await TableService.SaveChangesAsync(cancellationToken);
    }

}

