
namespace Application.Core.SqlDatabase_core.Commands.CreateSqlDatabase;

public record CreateSqlDatabaseCommand : IRequest<Guid>, IMapFrom<SqlDatabase>
{
     
   [PropConfig("عنوان فارسی")]
   public string FaName { get; init; }
    
   [PropConfig("عنوان اصلی")]
   public string EnName { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<CreateSqlDatabaseCommand, SqlDatabase>();
    }
}

public class CreateSqlDatabaseCommandHandler : IRequestHandler<CreateSqlDatabaseCommand, Guid>
{
    private SqlDatabaseService SqlDatabaseService;
    public CreateSqlDatabaseCommandHandler(SqlDatabaseService  SqlDatabaseService)
    {
        this.SqlDatabaseService  = SqlDatabaseService;
    }

    public async Task<Guid> Handle(CreateSqlDatabaseCommand request, CancellationToken cancellationToken)
    {
        SqlDatabase entity = SqlDatabaseService.mapper.Map<SqlDatabase>(request);

        SqlDatabaseService.Table.Add(entity);

        await SqlDatabaseService.SaveChangesAsync(cancellationToken);

        return entity.GUID;
    }
}


