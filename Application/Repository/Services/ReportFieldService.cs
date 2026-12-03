
namespace Application.Repository.Services;

public class ReportFieldService:BaseRepository<ReportField>
{
	private DapperRepository DapperRepository;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

	public ReportFieldService(IApplicationDbContext context, IMapper mapper, DapperRepository dapperRepository, Application.Core.Permission_core.ReportFieldPolicy policy) : base(context, mapper)
	{
		DapperRepository = dapperRepository;
        this.policy = policy;
	}

	public async Task AutoInsertFields(Guid ReportGUID, bool selectByDefault = true)
    {
         await DapperRepository.Exec(
	        @"
declare @MaxGoreder int=0;
select @MaxGoreder=ISNULL(MAX(ReportField.Gorder),0) from ReportField where ReportField.ReportGUID=@ReportGUID

insert into ReportField
(GUID, ReportGUID, ReportTableGUID, FieldGUID, Gorder, IsActive, Created)
select NEWID() GUID,@ReportGUID ReportGUID,null ReportTableGUID,Field.GUID FieldGUID,(ROW_NUMBER() over (order by newid()))+@MaxGoreder Gorder,
case
 when @SelectByDefault=0 then 0
 when @RoleGUID is not null and not exists (select 1 from Permission p where p.FieldGUID=Field.GUID and p.RoleGUID=@RoleGUID and p.OrglocationGUID='00000000-0000-0000-0000-000000000000' and p.IsDelete=0) then 0
 when Field.EnName in ('GUID','Created','CreatedBy','CreatedByIP','LastModified','LastModifiedBy','LastModifiedByIP','Deleted','DeletedBy','DeletedByIP','IsDelete','IsDeleted','OrgLocationGUID','Deactivated','DeactivatedBy','DeactivatedByIP','IsDeactivated') then 0
 else 1 end IsActive,
GETDATE() Created from Report
join [Table] on [Table].GUID=Report.TargetTableGUID
join Field on Field.TableGUID=[Table].GUID
where Report.GUID=@ReportGUID and Field.IsDelete=0 and [Table].IsDelete=0 and not exists (select top(1)1 from ReportField where ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID is null and ReportField.FieldGUID=Field.GUID)

select @MaxGoreder=ISNULL(MAX(ReportField.Gorder),0) from ReportField where ReportField.ReportGUID=@ReportGUID

insert into ReportField
(GUID, ReportGUID, ReportTableGUID, FieldGUID, Gorder, IsActive, Created)
select NEWID() GUID,@ReportGUID ReportGUID,ReportTable.GUID ReportTableGUID,Field.GUID FieldGUID,(ROW_NUMBER() over (order by newid()))+@MaxGoreder Gorder,
case
 when @SelectByDefault=0 then 0
 when @RoleGUID is not null and not exists (select 1 from Permission p where p.FieldGUID=Field.GUID and p.RoleGUID=@RoleGUID and p.OrglocationGUID='00000000-0000-0000-0000-000000000000' and p.IsDelete=0) then 0
 when Field.EnName in ('GUID','Created','CreatedBy','CreatedByIP','LastModified','LastModifiedBy','LastModifiedByIP','Deleted','DeletedBy','DeletedByIP','IsDelete','IsDeleted','OrgLocationGUID','Deactivated','DeactivatedBy','DeactivatedByIP','IsDeactivated') then 0
 else 1 end IsActive,
GETDATE() Created from ReportTable
join [Table] on [Table].GUID=ReportTable.ParentTableGUID
join Field on Field.TableGUID=[Table].GUID
where ReportTable.ReportGUID=@ReportGUID and Field.IsDelete=0 and [Table].IsDelete=0 and not exists (select top(1)1 from ReportField where ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID=ReportTable.GUID and ReportField.FieldGUID=Field.GUID) 
"
	        ,
	        new List<DapperParam>()
	        {
		        new DapperParam { Name = "ReportGUID", Value = ReportGUID},
            new DapperParam { Name = "RoleGUID", Value = policy.Role },
            new DapperParam { Name = "SelectByDefault", Value = selectByDefault },
	        });
    }
}

