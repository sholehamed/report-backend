using Application.Common.Models;

namespace Application.Core.ConditionGroup_core.Queries;

public record ConditionGroupFindByReportQuery(Guid ReportGUID) : IRequest<List<ConditionGroupFindByReportDTO>>
{
}

public record ConditionGroupFindByReportDTO : TreeNode<ConditionGroupFindByReportData, ConditionGroupFindByReportDTO>,
    IMapFrom<ConditionGroup>
{
    public void Mapping(Profile profile)
    {
        profile.CreateMap<ConditionGroup, ConditionGroupFindByReportDTO>()
            .ForMember(dest => dest.Key, opt => opt.MapFrom(src => src.GUID))
            .ForMember(dest => dest.Data, opt => opt.MapFrom(a => new ConditionGroupFindByReportData
            {
                ConditionCombinationType = a.ConditionCombinationType,
                TargetFieldName =((a.TargetField.ReportTableGUID!=null)?a.TargetField.ReportTable.ParentTableAlias:a.TargetField.Report.TargetTable.Name)+"." + " "+a.TargetField.Field.Name,
                IsGroup = a.IsGroup,
                OperatorName = a.Operator.Name,
                TargetValue = a.TargetValue,
            }));
    }
}

public record ConditionGroupFindByReportData
{
    [PropConfig("نوع ترکیب شرط")] public int ConditionCombinationType { get; init; }

    [PropConfig("کلید")] public Guid GUID { get; init; }
    
    [PropConfig("فیلد جهت مقایسه")] public string? TargetFieldName { get; set; }
    
    [PropConfig("رکورد از نوع گروه شرط می باشد")] public bool IsGroup { get; set; }
    
    [PropConfig("نوع مقایسه")] public string? OperatorName { get; set; }
    
    [PropConfig("مقدار جهت مقایسه")] public string? TargetValue { get; set; }

}

public class
    ConditionGroupFindByReportQueryHandler : IRequestHandler<ConditionGroupFindByReportQuery,
    List<ConditionGroupFindByReportDTO>>
{
    private ConditionGroupService ConditionGroupService;

    public ConditionGroupFindByReportQueryHandler(ConditionGroupService ConditionGroupService)
    {
        this.ConditionGroupService = ConditionGroupService;
    }

    public async Task<List<ConditionGroupFindByReportDTO>> Handle(ConditionGroupFindByReportQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<ConditionGroup> queryable = ConditionGroupService.Table.AsNoTracking();
        List<ConditionGroupFindByReportDTO> Data = await queryable
            .Where(a => a.ReportGUID == request.ReportGUID && a.PConditionGroupGUID == null)
            .ProjectTo<ConditionGroupFindByReportDTO>(ConditionGroupService.mapper.ConfigurationProvider).ToListAsync();
        foreach (var Item in Data)
        {
            await SetChild(queryable, Item);
        }

        return Data;
    }

    public async Task SetChild(IQueryable<ConditionGroup> queryable, ConditionGroupFindByReportDTO Item)
    {
        Item.Children = await queryable.Where(a =>
                a.PConditionGroupGUID == Item.Key
            ).OrderBy(a => a.Created)
            .ProjectTo<ConditionGroupFindByReportDTO>(ConditionGroupService.mapper.ConfigurationProvider)
            .ToListAsync();

        Item.Expanded = true;
        Item.Leaf = !Item.Children.Any();
        foreach (var child in Item.Children)
        {
            await SetChild(queryable, child);
        }
    }
}