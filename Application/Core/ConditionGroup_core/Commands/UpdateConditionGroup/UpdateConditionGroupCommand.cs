namespace Application.Core.ConditionGroup_core.Commands.UpdateConditionGroup;

public record UpdateConditionGroupCommand : IRequest, IMapFrom<ConditionGroup>
{
    [PropConfig("نوع ترکیب شرط")] public int ConditionCombinationType { get; init; }

    [PropConfig("کلید")] public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateConditionGroupCommand, ConditionGroup>();
    }
}

public class UpdateConditionGroupCommandHandler : IRequestHandler<UpdateConditionGroupCommand>
{
    private ConditionGroupService ConditionGroupService;

    public UpdateConditionGroupCommandHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task Handle(UpdateConditionGroupCommand request, CancellationToken cancellationToken)
    {
        ConditionGroup? OldEntity = await ConditionGroupService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);

        ConditionGroupService.mapper.Map(request, OldEntity);

        await ConditionGroupService.SaveChangesAsync(cancellationToken);
    }
}