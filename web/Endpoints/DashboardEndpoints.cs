using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.EntityFrameworkCore;

namespace Web.Endpoints;

// Automatically discovered by the existing EndpointGroupBase registration.
// Read-only inventory of registered metadata; no schema or configuration changes.
public sealed class Dashboard : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        app.MapGroup(this).MapGet("Statistics", GetStatistics)
            .WithName("GetDashboardStatistics")
            .Produces<DashboardStatistics>()
            .Produces(StatusCodes.Status403Forbidden);
    }

    public sealed record DashboardStatistics(int Reports, int Databases, int Tables, int Views,
        int UnknownSources, int Fields, int AllowedFields);

    public async Task<IResult> GetStatistics(HttpContext context, IApplicationDbContext db,
        ReportFieldPolicy policy, ISender sender, DapperRepository repository, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            // The same server-resolved active role and field policy used by the report designer.
            var role = policy.Role;
            var databases = db.SqlDatabase.AsNoTracking().Where(d => !d.IsDelete);
            var sources = await db.Table.AsNoTracking()
                .Where(t => !t.IsDelete && !t.SqlDatabase.IsDelete)
                .Select(t => new SourceReference(t.SqlDatabase.EnName, t.Schema, t.EnName))
                .ToListAsync(ct);
            var fields = await db.Field.AsNoTracking()
                .CountAsync(f => !f.IsDelete && !f.Table.IsDelete && !f.Table.SqlDatabase.IsDelete, ct);
            var allowed = await policy.AllowedFields(role)
                .CountAsync(f => !f.Table.SqlDatabase.IsDelete, ct);
            var databaseCount = await databases.CountAsync(ct);

            // Match the existing unified report inventory, including scoped independent reports.
            var reports = await sender.Send(new ReportWithPaginationQuery
                { IncludeIndependent = true, PageNumber = 1, PageSize = 1 }, ct);

            var (tableCount, viewCount) = await CountSourceTypes(repository, sources, ct);
            if (policy.Role != role) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Ok(new DashboardStatistics(reports.TotalCount, databaseCount, tableCount,
                viewCount, sources.Count - tableCount - viewCount, fields, allowed));
        }
        catch (ServiceExeption)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    private sealed class ObjectKind
    {
        public string SchemaName { get; set; } = "";
        public string ObjectName { get; set; } = "";
        public string Kind { get; set; } = "";
    }

    // Table and View share the same metadata entity. Query only SQL Server object types,
    // never source rows or credentials. Missing/inaccessible sources remain unclassified.
    private static async Task<(int Tables, int Views)> CountSourceTypes(DapperRepository repository,
        IReadOnlyList<SourceReference> sources, CancellationToken ct)
    {
        var tables = 0;
        var views = 0;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(8));

        foreach (var catalog in sources.GroupBy(s => s.Database))
        {
            foreach (var batch in catalog.Chunk(250))
            {
                ct.ThrowIfCancellationRequested();
                if (budget.IsCancellationRequested) return (tables, views);
                try
                {
                    var database = SqlSourceMetadata.Quote(catalog.Key);
                    var parameters = new DynamicParameters();
                    var predicates = new List<string>();
                    for (var i = 0; i < batch.Length; i++)
                    {
                        parameters.Add("schema" + i, batch[i].Schema);
                        parameters.Add("name" + i, batch[i].Name);
                        predicates.Add($"(s.name = @schema{i} AND o.name = @name{i})");
                    }
                    var sql = $"""
                        SELECT s.name AS SchemaName, o.name AS ObjectName,
                               RTRIM(o.type) AS Kind
                        FROM {database}.sys.objects o
                        JOIN {database}.sys.schemas s ON s.schema_id = o.schema_id
                        WHERE o.type IN ('U','V') AND ({string.Join(" OR ", predicates)});
                        """;
                    var rows = (await repository.Connection.QueryAsync<ObjectKind>(
                        new CommandDefinition(sql, parameters, commandTimeout: 4,
                            cancellationToken: budget.Token))).ToList();

                    foreach (var source in batch)
                    {
                        var exact = rows.Where(r => r.SchemaName == source.Schema && r.ObjectName == source.Name).ToList();
                        var matches = exact.Count > 0 ? exact : rows.Where(r =>
                            string.Equals(r.SchemaName, source.Schema, StringComparison.OrdinalIgnoreCase) &&
                            string.Equals(r.ObjectName, source.Name, StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Count != 1) continue;
                        if (matches[0].Kind == "U") tables++;
                        else if (matches[0].Kind == "V") views++;
                    }
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
                catch (Exception ex) when (ex is System.Data.Common.DbException or ServiceExeption or
                    InvalidOperationException or OperationCanceledException or TimeoutException)
                {
                    // A missing catalog or lack of metadata permissions must not break other counts.
                    // Skip the rest of this catalog and leave unverified sources unknown.
                    ct.ThrowIfCancellationRequested();
                    break;
                }
            }
        }
        return (tables, views);
    }
}
