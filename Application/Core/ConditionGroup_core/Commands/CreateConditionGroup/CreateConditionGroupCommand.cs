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
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public CreateConditionGroupCommandHandler(ConditionGroupService ConditionGroupService, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.ConditionGroupService = ConditionGroupService;
        this.policy = policy;
    }

    public async Task<Guid> Handle(CreateConditionGroupCommand request, CancellationToken cancellationToken)
    {
        if (request.PConditionGroupGUID is Guid parent && !await ConditionGroupService.Table.AnyAsync(c=>c.GUID==parent && c.ReportGUID==request.ReportGUID && c.IsGroup,cancellationToken))
            throw new Application.Common.Exceptions.ServiceExeption("گروه والد معتبر نیست.");
        if (!request.IsGroup)
        {
            if (request.TargetFieldGUID is not Guid field) throw new Application.Common.Exceptions.ServiceExeption("فیلد شرط الزامی است.");
            await policy.RequireReportField(request.ReportGUID,field,cancellationToken);
        }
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