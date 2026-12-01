

namespace Application.Core.SqlDatabase_core.Queries;

public record SqlDatabaseCmbQuery : IRequest<List<SqlDatabaseCmbDTO>>
{

}

public record SqlDatabaseCmbDTO : IMapFrom<SqlDatabase>
{

     [PropConfig("عنوان")]
    public string Title { get; init; }

    [PropConfig("کلید")]
    public Guid GUID { get; init; }



    public void Mapping(Profile profile)
    {
        profile.CreateMap<SqlDatabase, SqlDatabaseCmbDTO>().ForMember(x=>x.Title,opt=>opt.MapFrom(x=>x.FaName));
    }
}

public class
    SqlDatabaseCmbQueryHandler : IRequestHandler<SqlDatabaseCmbQuery,
    List<SqlDatabaseCmbDTO>>
{
    private SqlDatabaseService SqlDatabaseService;
    public SqlDatabaseCmbQueryHandler(SqlDatabaseService SqlDatabaseService)
    {
        this.SqlDatabaseService = SqlDatabaseService;
    }

    public async Task<List<SqlDatabaseCmbDTO>> Handle(SqlDatabaseCmbQuery request,
        CancellationToken cancellationToken)
    {
        
        return await SqlDatabaseService.Table.AsNoTracking()
            .ProjectTo<SqlDatabaseCmbDTO>(SqlDatabaseService.mapper.ConfigurationProvider).ToListAsync();
    }
}



