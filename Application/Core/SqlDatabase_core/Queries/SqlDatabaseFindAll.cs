

namespace Application.Core.SqlDatabase_core.Queries;

public record SqlDatabaseFindAllQuery : IRequest<List<SqlDatabaseFindAllDTO>>
{

}

public record SqlDatabaseFindAllDTO : IMapFrom<SqlDatabase>
{

    [PropConfig("عنوان فارسی")]
    public string FaName { get; init; }

    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<SqlDatabase, SqlDatabaseFindAllDTO>();
    }
}

public class
    SqlDatabaseFindAllQueryHandler : IRequestHandler<SqlDatabaseFindAllQuery,
    List<SqlDatabaseFindAllDTO>>
{
    private SqlDatabaseService SqlDatabaseService;
    public SqlDatabaseFindAllQueryHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task<List<SqlDatabaseFindAllDTO>> Handle(SqlDatabaseFindAllQuery request,
        CancellationToken cancellationToken)
    {
        
        return await SqlDatabaseService.Table.AsNoTracking()
            .ProjectTo<SqlDatabaseFindAllDTO>(SqlDatabaseService.mapper.ConfigurationProvider).ToListAsync();
    }
}



