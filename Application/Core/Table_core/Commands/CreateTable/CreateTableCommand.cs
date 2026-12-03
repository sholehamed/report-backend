using Application.Core.Report_core.Queries;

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
    public bool? EnableSoftDeleteFilter { get; init; }
    public string? SoftDeleteColumn { get; init; }
    public bool? EnableOrgLocationFilter { get; init; }
    public string? OrgLocationColumn { get; init; }
    public List<Application.Core.Table_core.Commands.SourceFieldInput>? Fields { get; init; }
    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateTableCommand, Table>().ForMember(x => x.Fields, opt => opt.Ignore());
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
        await Application.Core.Table_core.Commands.SourceFieldRegistration.ValidateCategory(TableService.db,request.CategoryGUID,cancellationToken);
        var source = await mediator.Send(new Application.Core.Table_core.Queries.InspectSourceQuery(request.SqlDatabaseGUID,request.Schema,request.EnName),cancellationToken);
        Table entity = TableService.mapper.Map<Table>(request);

        new SourceFilterSettings(request.EnableSoftDeleteFilter,request.SoftDeleteColumn,request.EnableOrgLocationFilter,request.OrgLocationColumn).Normalize(source).Apply(entity);
        var fields = Application.Core.Table_core.Commands.SourceFieldRegistration.Prepare(entity.GUID,source,request.Fields,Array.Empty<Field>());
        TableService.Table.Add(entity);
        TableService.db.Field.AddRange(fields);

        await TableService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


