using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;

namespace Application.Core.Table_core.Queries;

public record InspectSourceQuery(Guid SqlDatabaseGUID, string Schema, string Name) : IRequest<SqlSourceInfo>;
public sealed class InspectSourceHandler(IApplicationDbContext db, SqlSourceMetadata metadata) : IRequestHandler<InspectSourceQuery,SqlSourceInfo>
{
    public async Task<SqlSourceInfo> Handle(InspectSourceQuery request,CancellationToken ct)
    {
        var catalog = await db.SqlDatabase.AsNoTracking().FirstOrDefaultAsync(x => x.GUID == request.SqlDatabaseGUID,ct);
        if (catalog == null) throw new ServiceExeption("کاتالوگ یافت نشد.");
        var reference = new SourceReference(catalog.EnName,request.Schema,request.Name);
        return (await metadata.ReadAsync(new[]{reference},ct))[reference];
    }
}
