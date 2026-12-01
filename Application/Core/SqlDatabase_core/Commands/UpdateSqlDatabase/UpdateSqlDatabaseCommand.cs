
namespace Application.Core.SqlDatabase_core.Commands.UpdateSqlDatabase;

public record UpdateSqlDatabaseCommand : IRequest, IMapFrom<SqlDatabase>
{
 
   [PropConfig("عنوان فارسی")]
   public string FaName { get; init; }
 
   [PropConfig("عنوان اصلی")]
   public string EnName { get; init; }
 
   [PropConfig("کلید")]
   public Guid GUID { get; init; }

    public void Mapping(Profile profile)
    {
        profile.CreateMap<UpdateSqlDatabaseCommand, SqlDatabase>();
    }
}

public class UpdateSqlDatabaseCommandHandler : IRequestHandler<UpdateSqlDatabaseCommand>
{
    private SqlDatabaseService SqlDatabaseService;

    public UpdateSqlDatabaseCommandHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task Handle(UpdateSqlDatabaseCommand request, CancellationToken cancellationToken)
    {
        SqlDatabase? OldEntity = await SqlDatabaseService.Table
            .FindAsync(request.GUID, cancellationToken);

        Guard.Against.NotFound(request.GUID, OldEntity);
        
        SqlDatabaseService.mapper.Map(request, OldEntity);
        
        await SqlDatabaseService.SaveChangesAsync(cancellationToken);
    }
}

