using Application.Core.Report_core.Queries;

namespace Application.Core.ReportTable_core.Queries;

public record ReportTableFindByReportQuery(Guid ReportGUID) : IRequest<List<ReportTableFindByReportDTO>>
{
}

public record ReportTableFindByReportDTO : IMapFrom<ReportTable>
{

    [PropConfig("نام جدول پدر در کوری")] public string ParentTableAlias { get; init; }

    [PropConfig("کد جدول پدر")] public Guid? ParentTableGUID { get; init; }
    [PropConfig("جدول پدر")] public string? ParentTableEnName { get; init; }
    [PropConfig("عنوان فارسی جدول پدر")] public string? ParentTableFaName { get; init; }
    
    [PropConfig("تمامی فیلد ها فعال می باشد")] public bool IsActive { get; init; }

    [PropConfig("کلید")] public Guid GUID { get; init; }
    public string? ChildTableAlias { get; init; }
    public string? ChildColumnName { get; init; }
    public string? ParentColumnName { get; init; }
    public int Level { get; init; }
    public string? SourceLabel { get; init; }
    public string? SourcePath { get; init; }
    [System.Text.Json.Serialization.JsonIgnore] public string? JoinConditionsJson { get; init; }
    public string? ConditionSummary { get; init; }
    

    public void Mapping(Profile profile)
    {
        profile.CreateMap<ReportTable, ReportTableFindByReportDTO>()
            .ForMember(src => src.ParentTableEnName, opt => opt.MapFrom(dest => dest.ParentTable.EnName))
            .ForMember(src => src.ParentTableFaName, opt => opt.MapFrom(dest => dest.ParentTable.Name))
            ;
    }
}

public class
    ReportTableFindByReportQueryHandler : IRequestHandler<ReportTableFindByReportQuery,
    List<ReportTableFindByReportDTO>>
{
    private ReportTableService ReportTableService;
    private DapperRepository DapperRepository;

    public ReportTableFindByReportQueryHandler(ReportTableService reportTableService, DapperRepository dapperRepository)
    {
        ReportTableService = reportTableService;
        DapperRepository = dapperRepository;
    }

    public async Task<List<ReportTableFindByReportDTO>> Handle(ReportTableFindByReportQuery request,
        CancellationToken cancellationToken)
    {
        List<ReportTableFindByReportDTO> ReportTableFindByReportDTOs = (await DapperRepository.GetAllAsync<ReportTableFindByReportDTO>(
                    @"
select [Table].EnName ParentTableAlias,[Table].GUID ParentTableGUID,[Table].EnName ParentTableEnName,[Table].Name ParentTableFaName,CAST('00000000-0000-0000-0000-000000000000' as uniqueidentifier) GUID,CAST(NULL as nvarchar(256)) ChildTableAlias,CAST(NULL as nvarchar(256)) ChildColumnName,CAST(NULL as nvarchar(256)) ParentColumnName,1 Level,CAST(NULL as nvarchar(max)) JoinConditionsJson,
case 
 when exists (select top(1)1 from ReportField where ReportField.IsActive=0 and ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID is null) then 0
 else 1
end IsActive
from Report
join [Table] on [Table].GUID=Report.TargetTableGUID
where Report.GUID=@ReportGUID

union all

select ReportTable.ParentTableAlias ParentTableAlias,[Table].GUID ParentTableGUID,[Table].EnName ParentTableEnName,[Table].Name ParentTableFaName,ReportTable.GUID GUID,ReportTable.ChildTableAlias,ReportTable.ChildColumnName,ReportTable.ParentColumnName,ReportTable.Level,ReportTable.JoinConditionsJson,
case 
 when exists (select top(1)1 from ReportField where ReportField.IsActive=0 and ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID=ReportTable.GUID) then 0
 else 1
end IsActive
from ReportTable
join [Table] on [Table].GUID=ReportTable.ParentTableGUID
 where ReportTable.ReportGUID=@ReportGUID
 order by Level,GUID
",
                    new List<DapperParam>()
                    {
                        new DapperParam { Name = "ReportGUID", Value = request.ReportGUID },
                    }))
                .ToList();

        var root=ReportTableFindByReportDTOs.FirstOrDefault(r=>r.GUID==Guid.Empty)?.ParentTableGUID;
        if(!root.HasValue)return ReportTableFindByReportDTOs;
        var labels=await ReportSourceLabels.Read(ReportTableService.db,request.ReportGUID,root.Value,cancellationToken);
        return ReportTableFindByReportDTOs.Select(r=>labels.TryGetValue(r.GUID,out var label)?r with{SourceLabel=label.Label,SourcePath=label.Path,ConditionSummary=JoinConditionSql.Describe(r.JoinConditionsJson,r.ChildTableAlias??"",r.ParentTableAlias)}:r).ToList();
    }
}