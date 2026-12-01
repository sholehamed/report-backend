
namespace Application.Core.Field_core.Commands.DeleteField;

public record DeleteFieldCommand(Guid GUID) : IRequest;

public class DeleteFieldCommandHandler : IRequestHandler<DeleteFieldCommand>
{
    private FieldService FieldService;

    public DeleteFieldCommandHandler(FieldService FieldService)
    {
        this.FieldService = FieldService;
    }

    public async Task Handle(DeleteFieldCommand request, CancellationToken cancellationToken)
    {
        var entity = await FieldService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        FieldService.Table.Remove(entity);

        await FieldService.SaveChangesAsync(cancellationToken);
    }

}

