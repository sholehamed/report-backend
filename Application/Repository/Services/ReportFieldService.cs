
namespace Application.Repository.Services;

public class ReportFieldService:BaseRepository<ReportField>
{
	private DapperRepository DapperRepository;

	public ReportFieldService(IApplicationDbContext context, IMapper mapper, DapperRepository dapperRepository) : base(context, mapper)
	{
		DapperRepository = dapperRepository;
	}

	public async Task AutoInsertFields(Guid ReportGUID)
    {
         await DapperRepository.Exec(
	        @"
declare @MaxGoreder int=0;
select @MaxGoreder=ISNULL(MAX(ReportField.Gorder),0) from ReportField where ReportField.ReportGUID=@ReportGUID

insert into ReportField
(GUID, ReportGUID, ReportTableGUID, FieldGUID, Gorder, IsActive, Created)
select NEWID() GUID,@ReportGUID ReportGUID,null ReportTableGUID,Field.GUID FieldGUID,(ROW_NUMBER() over (order by newid()))+@MaxGoreder Gorder,
case 
 when Field.EnName in ('GUID','Created','CreatedBy','CreatedByIP','LastModified','LastModifiedBy','LastModifiedByIP','Deleted','DeletedBy','DeletedByIP','IsDelete','Deactivated','DeactivatedBy','DeactivatedByIP','IsDeactivated') then 0
 else 1 end IsActive,
GETDATE() Created from Report
join [Table] on [Table].GUID=Report.TargetTableGUID
join Field on Field.TableGUID=[Table].GUID
where Report.GUID=@ReportGUID and not exists (select top(1)1 from ReportField where ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID is null and ReportField.FieldGUID=Field.GUID)

select @MaxGoreder=ISNULL(MAX(ReportField.Gorder),0) from ReportField where ReportField.ReportGUID=@ReportGUID

insert into ReportField
(GUID, ReportGUID, ReportTableGUID, FieldGUID, Gorder, IsActive, Created)
select NEWID() GUID,@ReportGUID ReportGUID,ReportTable.GUID ReportTableGUID,Field.GUID FieldGUID,(ROW_NUMBER() over (order by newid()))+@MaxGoreder Gorder,
case 
 when Field.EnName in ('GUID','Created','CreatedBy','CreatedByIP','LastModified','LastModifiedBy','LastModifiedByIP','Deleted','DeletedBy','DeletedByIP','IsDelete','Deactivated','DeactivatedBy','DeactivatedByIP','IsDeactivated') then 0
 else 1 end IsActive,
GETDATE() Created from ReportTable
join [Table] on [Table].GUID=ReportTable.ParentTableGUID
join Field on Field.TableGUID=[Table].GUID
where ReportTable.ReportGUID=@ReportGUID and not exists (select top(1)1 from ReportField where ReportField.ReportGUID=@ReportGUID and ReportField.ReportTableGUID=ReportTable.GUID and ReportField.FieldGUID=Field.GUID) 
"
	        ,
	        new List<DapperParam>()
	        {
		        new DapperParam { Name = "ReportGUID", Value = ReportGUID},
	        });
    }
}

