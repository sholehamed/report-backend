using Application.Core.Report_core.Queries;
using Application.Common.Exceptions;

namespace Application.Core.TableRelation_core.Commands.CreateTableRelation;

public record CreateTableRelationCommand : IRequest<Guid>, IMapFrom<TableRelation>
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


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateTableRelationCommand, TableRelation>();
    }
}

public class CreateTableRelationCommandHandler : IRequestHandler<CreateTableRelationCommand, Guid>
{
    private TableRelationService TableRelationService;
    public CreateTableRelationCommandHandler(TableRelationService  TableRelationService)
    {
        this.TableRelationService  = TableRelationService;
    }

    public async Task<Guid> Handle(CreateTableRelationCommand request, CancellationToken cancellationToken)
    {
        var json=JoinConditionSql.Write(request.Conditions);
        await TableRelationService.ValidateKeys(request.SrcTableGUID,request.DestTableGUID,request.SrcKey,request.DestKey,cancellationToken,conditionsJson:json);
        TableRelation entity = TableRelationService.mapper.Map<TableRelation>(request);

        entity.JoinConditionsJson=json;
        TableRelationService.Table.Add(entity);

        await TableRelationService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


