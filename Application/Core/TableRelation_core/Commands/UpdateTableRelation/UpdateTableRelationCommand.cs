using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;

namespace Application.Core.TableRelation_core.Commands.UpdateTableRelation;

public record UpdateTableRelationCommand : IRequest, IMapFrom<TableRelation>
{
 
   [PropConfig("جدول مبدا")]
   public Guid SrcTableGUID { get; init; }
 
   [PropConfig("جدول پدر")]
   public Guid DestTableGUID { get; init; }
 
   [PropConfig("عنوان ستون مبدا")]
   public string SrcKey { get; init; }
 
   [PropConfig("عنوان ستون مقصد")]
   public string DestKey { get; init; }
   public List<JoinCondition>? Conditions { get; init; }
   public bool ApplyToExistingReports { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateTableRelationCommand, TableRelation>();
    }
}

public class UpdateTableRelationCommandHandler : IRequestHandler<UpdateTableRelationCommand>
{
    private TableRelationService TableRelationService;

    public UpdateTableRelationCommandHandler(TableRelationService TableRelationService)
    {
        this.TableRelationService = TableRelationService;
    }

    public async Task Handle(UpdateTableRelationCommand request, CancellationToken cancellationToken)
    {
        TableRelation? OldEntity = await TableRelationService.Table
            .SingleOrDefaultAsync(r=>r.GUID==request.GUID,cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        var json=request.Conditions==null?OldEntity!.JoinConditionsJson:JoinConditionSql.Write(request.Conditions);
        await TableRelationService.ValidateKeys(request.SrcTableGUID,request.DestTableGUID,request.SrcKey,request.DestKey,cancellationToken,request.GUID,json);
        
        if(request.ApplyToExistingReports)
        {
            if(OldEntity!.SrcTableGUID!=request.SrcTableGUID||OldEntity.DestTableGUID!=request.DestTableGUID||
               OldEntity.SrcKey!=request.SrcKey||OldEntity.DestKey!=request.DestKey)
                throw new ServiceExeption("برای اعمال روی گزارش‌های قبلی، کلید و جدول اصلی رابطه نباید تغییر کند.");
            var joins=await TableRelationService.db.ReportTable.Where(j=>j.TableRelationGUID==request.GUID).ToListAsync(cancellationToken);
            foreach(var j in joins)
            {
                if(j.ChildTableGUID==request.SrcTableGUID&&j.ParentTableGUID==request.DestTableGUID&&j.ChildColumnName==request.SrcKey&&j.ParentColumnName==request.DestKey)
                    j.JoinConditionsJson=json;
                else if(j.ChildTableGUID==request.DestTableGUID&&j.ParentTableGUID==request.SrcTableGUID&&j.ChildColumnName==request.DestKey&&j.ParentColumnName==request.SrcKey)
                    j.JoinConditionsJson=JoinConditionSql.Reverse(json);
                else throw new ServiceExeption("یکی از گزارش‌های قبلی از کلید قدیمی رابطه استفاده می‌کند؛ اعمال همگانی متوقف شد.");
            }
        }
        TableRelationService.mapper.Map(request, OldEntity);
        // Older clients without Conditions preserve the stored condition document unless explicitly supplied.
        if(request.Conditions!=null)OldEntity!.JoinConditionsJson=json;
        
        await TableRelationService.SaveChangesAsync(cancellationToken);
    }
}

