
namespace Application.Core.Table_core.Commands.CreateTable;

public record CreateTableCommand : IRequest<Guid>, IMapFrom<Table>
{
     
   [PropConfig("دیتا بیس")]
   public Guid SqlDatabaseGUID { get; init; }
    
   [PropConfig("عنوان فارسی")]
   public string Name { get; init; }
    
   [PropConfig("عنوان اصلی")]
   public string EnName { get; init; }
    
   [PropConfig("عنوان کلید")]
   public string KeyName { get; init; }
    
   [PropConfig("اسکیما")]
   public string Schema { get; init; }

    [PropConfig("دسته بندی")]
    public Guid CategoryGUID { get; set; }
    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateTableCommand, Table>();
    }
}

public class CreateTableCommandHandler : IRequestHandler<CreateTableCommand, Guid>
{
    private TableService TableService;
    private readonly IMediator mediator;
    public CreateTableCommandHandler(TableService  TableService, IMediator mediator)
    {
        this.TableService  = TableService;
        this.mediator = mediator;
    }

    public async Task<Guid> Handle(CreateTableCommand request, CancellationToken cancellationToken)
    {
        await mediator.Send(new Application.Core.Table_core.Queries.InspectSourceQuery(request.SqlDatabaseGUID,request.Schema,request.EnName),cancellationToken);
        Table entity = TableService.mapper.Map<Table>(request);

        TableService.Table.Add(entity);

        await TableService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


