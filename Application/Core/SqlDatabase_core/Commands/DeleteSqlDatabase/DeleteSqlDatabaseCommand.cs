
namespace Application.Core.SqlDatabase_core.Commands.DeleteSqlDatabase;

public record DeleteSqlDatabaseCommand(Guid GUID) : IRequest;

public class DeleteSqlDatabaseCommandHandler : IRequestHandler<DeleteSqlDatabaseCommand>
{
    private SqlDatabaseService SqlDatabaseService;

    public DeleteSqlDatabaseCommandHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task Handle(DeleteSqlDatabaseCommand request, CancellationToken cancellationToken)
    {
        var entity = await SqlDatabaseService.Table
            .FindAsync(new object[] { request.GUID }, cancellationToken);

        Guard.Against.NotFound(request.GUID, entity);

        SqlDatabaseService.Table.Remove(entity);

        await SqlDatabaseService.SaveChangesAsync(cancellationToken);
    }

}

