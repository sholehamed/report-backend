
namespace Application.Core.TableRelation_core.Commands.DeleteTableRelation;

public record DeleteTableRelationCommand(Guid GUID) : IRequest;

public class DeleteTableRelationCommandHandler : IRequestHandler<DeleteTableRelationCommand>
{
    private TableRelationService TableRelationService;

    public DeleteTableRelationCommandHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task Handle(DeleteTableRelationCommand request, CancellationToken cancellationToken)
    {
        var entity = await TableRelationService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        TableRelationService.Table.Remove(entity);

        await TableRelationService.SaveChangesAsync(cancellationToken);
    }

}

