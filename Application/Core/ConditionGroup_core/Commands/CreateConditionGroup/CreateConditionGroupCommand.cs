namespace Application.Core.ConditionGroup_core.Commands.CreateConditionGroup;

public record CreateConditionGroupCommand : IRequest<Guid>, IMapFrom<ConditionGroup>
{
    [PropConfig("گزارش")] public Guid ReportGUID { get; init; }
    [PropConfig("گروه پدر")] public Guid? PConditionGroupGUID { get; init; }

    [PropConfig("نوع ترکیب شرط")] public int ConditionCombinationType { get; init; }
    
    [PropConfig("فیلد جهت مقایسه")] public Guid? TargetFieldGUID { get; set; }
    
    [PropConfig("رکورد از نوع گروه شرط می باشد")] public bool IsGroup { get; set; }
    
    [PropConfig("نوع مقایسه")] public Guid? OperatorGUID { get; set; }
    
    [PropConfig("مقدار جهت مقایسه")] public string? TargetValue { get; set; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateConditionGroupCommand, ConditionGroup>();
    }
}

public class CreateConditionGroupCommandHandler : IRequestHandler<CreateConditionGroupCommand, Guid>
{
    private ConditionGroupService ConditionGroupService;

    public CreateConditionGroupCommandHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task<Guid> Handle(CreateConditionGroupCommand request, CancellationToken cancellationToken)
    {
        ConditionGroup entity = ConditionGroupService.mapper.Map<ConditionGroup>(request);

        entity.ConditionCombinationType = 1;
        if (request.PConditionGroupGUID.HasValue == false)
        {
            ConditionGroup? Parent = ConditionGroupService.Table.FirstOrDefault(a =>
                a.ReportGUID == request.ReportGUID && a.PConditionGroupGUID == null);
            if (Parent != null)
            {
                entity.PConditionGroupGUID = Parent.GUID;
            }
        }

        ConditionGroupService.Table.Add(entity);

        await ConditionGroupService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}