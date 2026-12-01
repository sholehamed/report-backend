using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;

namespace Application.Core.Table_core.Queries;

public record InspectSourceQuery(Guid SqlDatabaseGUID, string Schema, string Name, Guid? TableGuid = null) : IRequest<SqlSourceInfo>;
public sealed class InspectSourceHandler(IApplicationDbContext db, SqlSourceMetadata metadata) : IRequestHandler<InspectSourceQuery,SqlSourceInfo>
{
    public async Task<SqlSourceInfo> Handle(InspectSourceQuery request,CancellationToken ct)
    {
        var catalog = await db.SqlDatabase.AsNoTracking().FirstOrDefaultAsync(x => x.GUID == request.SqlDatabaseGUID,ct);
        if (catalog == null) throw new ServiceExeption("کاتالوگ یافت نشد.");
        var reference = new SourceReference(catalog.EnName,request.Schema,request.Name);
        var source = (await metadata.ReadAsync(new[]{reference},ct))[reference];
        if (request.TableGuid is { } tableId)
        {
            var table = await db.Table.AsNoTracking().FirstOrDefaultAsync(t=>t.GUID==tableId,ct);
            if (table == null || table.SqlDatabaseGUID != request.SqlDatabaseGUID || table.Schema != request.Schema || table.EnName != request.Name)
                throw new ServiceExeption("منبع ثبت شده با ساختار انتخابی مطابقت ندارد.");
            var fields = await db.Field.AsNoTracking().Where(f=>f.TableGUID==tableId)
                .Select(f=>new RegisteredSourceField(f.GUID,f.EnName,f.Name)).ToListAsync(ct);
            source = source with {RegisteredFields=fields};
        }
        return source;
    }
}
