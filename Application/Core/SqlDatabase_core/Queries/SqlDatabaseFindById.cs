
namespace Application.Core.SqlDatabase_core.Queries;

public record SqlDatabaseFindByIdQuery(Guid GUID) : IRequest<SqlDatabaseFindByIdDTO>;

public record SqlDatabaseFindByIdDTO : IMapFrom<SqlDatabase>
{
    
    [PropConfig("عنوان فارسی")]
    public string FaName { get; init; }
    
    [PropConfig("عنوان اصلی")]
    public string EnName { get; init; }
    
    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<SqlDatabase, SqlDatabaseFindByIdDTO>();
    }
}

public class
    SqlDatabaseFindByIdQueryHandler : IRequestHandler<SqlDatabaseFindByIdQuery, SqlDatabaseFindByIdDTO>
{
    private SqlDatabaseService SqlDatabaseService;

    public SqlDatabaseFindByIdQueryHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task<SqlDatabaseFindByIdDTO> Handle(SqlDatabaseFindByIdQuery request,
        CancellationToken cancellationToken)
    {
        SqlDatabaseFindByIdDTO? Data = SqlDatabaseService.Table.AsNoTracking().Where(a=>a.GUID==request.GUID)
            .ProjectTo<SqlDatabaseFindByIdDTO>(SqlDatabaseService.mapper.ConfigurationProvider).FirstOrDefault();
        Guard.Against.NotFound(request.GUID, Data);
        return Data;
    }
}

