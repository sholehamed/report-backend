
namespace Application.Core.Table_core.Commands.UpdateTable;

public record UpdateTableCommand : IRequest, IMapFrom<Table>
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
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }
    [PropConfig("دسته بندی")]
    public Guid CategoryGUID { get; set; }
    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateTableCommand, Table>();
    }
}

public class UpdateTableCommandHandler : IRequestHandler<UpdateTableCommand>
{
    private TableService TableService;

    public UpdateTableCommandHandler(TableService TableService)
    {
        this.TableService = TableService;
    }

    public async Task Handle(UpdateTableCommand request, CancellationToken cancellationToken)
    {
        Table? OldEntity = await TableService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        TableService.mapper.Map(request, OldEntity);
        
        await TableService.SaveChangesAsync(cancellationToken);
    }
}

