
namespace Application.Core.ConditionGroup_core.Commands.DeleteConditionGroup;

public record DeleteConditionGroupCommand(Guid GUID) : IRequest;

public class DeleteConditionGroupCommandHandler : IRequestHandler<DeleteConditionGroupCommand>
{
    private ConditionGroupService ConditionGroupService;

    public DeleteConditionGroupCommandHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task Handle(DeleteConditionGroupCommand request, CancellationToken cancellationToken)
    {
        var entity = await ConditionGroupService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        List<ConditionGroup> RemoveList =
            ConditionGroupService.Table.Where(a => a.Path.StartsWith(entity.Path)).ToList();

        foreach (ConditionGroup conditionGroup in RemoveList)
        {
            ConditionGroupService.Table.Remove(conditionGroup);
        }
      
        await ConditionGroupService.SaveChangesAsync(cancellationToken);
    }

}

