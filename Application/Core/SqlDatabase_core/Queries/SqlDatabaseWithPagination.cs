
using Application.Common.Models;

namespace Application.Core.SqlDatabase_core.Queries;

public record SqlDatabaseWithPaginationQuery : PageFilter<SqlDatabase, SqlDatabaseWithPaginationDTO>
{
}

public record SqlDatabaseWithPaginationDTO : IMapFrom<SqlDatabase>
{

    [PropConfig("عنوان فارسی")]
    public string FaName { get; init; }

    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<SqlDatabase, SqlDatabaseWithPaginationDTO>();
    }
}

public class
    SqlDatabaseWithPaginationQueryHandler : IRequestHandler<SqlDatabaseWithPaginationQuery,
    PaginatedList<SqlDatabaseWithPaginationDTO>>
{
    private SqlDatabaseService SqlDatabaseService;
    public SqlDatabaseWithPaginationQueryHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task<PaginatedList<SqlDatabaseWithPaginationDTO>> Handle(SqlDatabaseWithPaginationQuery request,
        CancellationToken cancellationToken)
    {
        IQueryable<SqlDatabase> queryable = SqlDatabaseService.Table;
        return await request.ToPaging( queryable,SqlDatabaseService.mapper);
    }
}

