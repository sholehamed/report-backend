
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
    public CreateTableCommandHandler(TableService  TableService)
    {
        this.TableService  = TableService;
    }

    public async Task<Guid> Handle(CreateTableCommand request, CancellationToken cancellationToken)
    {
        Table entity = TableService.mapper.Map<Table>(request);

        TableService.Table.Add(entity);

        await TableService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


