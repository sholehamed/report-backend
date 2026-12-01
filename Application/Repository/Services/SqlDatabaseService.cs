
namespace Application.Repository.Services;

public class SqlDatabaseService:BaseRepository<SqlDatabase>
{
    public SqlDatabaseService(IApplicationDbContext context, IMapper mapper) : base(context, mapper)
    {
    }
}

