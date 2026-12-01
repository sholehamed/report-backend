
namespace Application.Core.Operator_core.Commands.DeleteOperator;

public record DeleteOperatorCommand(Guid GUID) : IRequest;

public class DeleteOperatorCommandHandler : IRequestHandler<DeleteOperatorCommand>
{
    private OperatorService OperatorService;

    public DeleteOperatorCommandHandler(OperatorService OperatorService)
    {
        this.OperatorService = OperatorService;
    }

    public async Task Handle(DeleteOperatorCommand request, CancellationToken cancellationToken)
    {
        var entity = await OperatorService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        OperatorService.Table.Remove(entity);

        await OperatorService.SaveChangesAsync(cancellationToken);
    }

}

