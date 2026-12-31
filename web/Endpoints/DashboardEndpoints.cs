using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Dapper;
using Infrastructure;
using Infrastructure.Data;
using Microsoft.Data.SqlClient;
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
        ReportFieldPolicy policy, ISender sender, CatalogQueryConnectionResolver connections,
        IConfiguration configuration, CancellationToken ct)
    {
        context.Response.Headers.CacheControl = "no-store";
        try
        {
            // The same server-resolved active role and field policy used by the report designer.
            var role = policy.Role;
            var databases = db.SqlDatabase.AsNoTracking().Where(d => !d.IsDelete);
            var sources = await db.Table.AsNoTracking()
                .Where(t => !t.IsDelete && !t.SqlDatabase.IsDelete)
                .Select(t => new RegisteredSource(t.SqlDatabaseGUID, t.SqlDatabase.EnName, t.Schema, t.EnName))
                .ToListAsync(ct);
            var fields = await db.Field.AsNoTracking()
                .CountAsync(f => !f.IsDelete && !f.Table.IsDelete && !f.Table.SqlDatabase.IsDelete, ct);
            var allowed = await policy.AllowedFields(role)
                .CountAsync(f => !f.Table.SqlDatabase.IsDelete, ct);
            var databaseCount = await databases.CountAsync(ct);

            // Match the existing unified report inventory, including scoped independent reports.
            var reports = await sender.Send(new ReportWithPaginationQuery
                { IncludeIndependent = true, PageNumber = 1, PageSize = 1 }, ct);

            var (tableCount, viewCount) = await CountSourceTypes(connections, configuration, sources, ct);
            if (policy.Role != role) return Results.StatusCode(StatusCodes.Status403Forbidden);
            return Results.Ok(new DashboardStatistics(reports.TotalCount, databaseCount, tableCount,
                viewCount, sources.Count - tableCount - viewCount, fields, allowed));
        }
        catch (ServiceExeption)
        {
            return Results.StatusCode(StatusCodes.Status403Forbidden);
        }
    }

    private sealed record RegisteredSource(Guid CatalogGuid, string Database, string Schema, string Name);

    private sealed class SessionIdentity
    {
        public string Catalog { get; set; } = "";
        public string LoginName { get; set; } = "";
        public string EffectiveLogin { get; set; } = "";
    }

    private sealed class ObjectKind
    {
        public int Position { get; set; }
        public string Kind { get; set; } = "";
    }

    // Only registered objects are classified. Resolve by catalog GUID (different
    // servers can contain identically named databases). Fall back to the operator's
    // legacy SQL connection only when no dedicated connection was configured.
    private static async Task<(int Tables, int Views)> CountSourceTypes(CatalogQueryConnectionResolver connections,
        IConfiguration configuration, IReadOnlyList<RegisteredSource> sources, CancellationToken ct)
    {
        var tables = 0;
        var views = 0;
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(20));

        foreach (var catalog in sources.GroupBy(s => new { s.CatalogGuid, s.Database }))
        {
            ct.ThrowIfCancellationRequested();
            if (budget.IsCancellationRequested) break;

            // Limit each catalog independently so a broken server does not block the rest.
            using var catalogBudget = CancellationTokenSource.CreateLinkedTokenSource(budget.Token);
            catalogBudget.CancelAfter(TimeSpan.FromSeconds(5));
            var token = catalogBudget.Token;
            try
            {
                var database = catalog.Key.Database;
                if (string.IsNullOrWhiteSpace(database)) continue;
                var secret = await connections.Resolve(catalog.Key.CatalogGuid, database, token);
                var dedicated = !string.IsNullOrWhiteSpace(secret);
                var options = new SqlConnectionStringBuilder(dedicated
                    ? secret!
                    : ReportHostConfiguration.RequireSqlServerConnectionString(configuration));
                // Never reinterpret a dedicated connection pointing at a different database.
                if (dedicated && (options.InitialCatalog != database || options.IntegratedSecurity ||
                    string.IsNullOrWhiteSpace(options.UserID) || string.IsNullOrEmpty(options.Password))) continue;
                if (string.IsNullOrWhiteSpace(options.DataSource) || !string.IsNullOrEmpty(options.AttachDBFilename)) continue;
                options.InitialCatalog = database;
                options.ApplicationIntent = ApplicationIntent.ReadOnly;
                options.ConnectTimeout = 4;
                options.PersistSecurityInfo = false;
                options.Pooling = false;
                options.Enlist = false;
                options.MultipleActiveResultSets = false;

                await using var connection = new SqlConnection(options.ConnectionString);
                await connection.OpenAsync(token);
                var session = await connection.QuerySingleAsync<SessionIdentity>(new CommandDefinition(
                    "SELECT DB_NAME() AS Catalog, ORIGINAL_LOGIN() AS LoginName, SUSER_SNAME() AS EffectiveLogin;",
                    commandTimeout: 4, cancellationToken: token));
                if (!string.Equals(session.Catalog, database, dedicated ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))
                    continue;
                if (dedicated && (!string.Equals(session.LoginName, options.UserID, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(session.EffectiveLogin, session.LoginName, StringComparison.Ordinal))) continue;

                foreach (var batch in catalog.Chunk(250))
                {
                    token.ThrowIfCancellationRequested();
                    var parameters = new DynamicParameters();
                    var values = new List<string>();
                    for (var i = 0; i < batch.Length; i++)
                    {
                        parameters.Add("schema" + i, batch[i].Schema);
                        parameters.Add("name" + i, batch[i].Name);
                        values.Add($"({i}, @schema{i}, @name{i})");
                    }

                    // Use the connected database's catalog and collation. The ordinal
                    // maps each match back to its registered source, not a physical
                    // object elsewhere on the server. No source data is read.
                    var sql = $"""
                        SELECT requested.[Position], RTRIM(o.type) AS Kind
                        FROM (VALUES {string.Join(", ", values)}) AS requested([Position], SchemaName, ObjectName)
                        JOIN sys.schemas s ON s.name = requested.SchemaName
                        JOIN sys.objects o ON o.schema_id = s.schema_id AND o.name = requested.ObjectName
                        WHERE o.type IN ('U','V');
                        """;
                    var rows = (await connection.QueryAsync<ObjectKind>(
                        new CommandDefinition(sql, parameters, commandTimeout: 4, cancellationToken: token))).ToList();

                    foreach (var match in rows.GroupBy(r => r.Position))
                    {
                        if (match.Key < 0 || match.Key >= batch.Length || match.Count() != 1) continue;
                        if (match.First().Kind == "U") tables++;
                        else if (match.First().Kind == "V") views++;
                    }
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
            catch (Exception ex) when (ex is System.Data.Common.DbException or ServiceExeption or
                InvalidOperationException or ArgumentException or OperationCanceledException or TimeoutException)
            {
                // Invalid dedicated credentials are never retried with privileged
                // legacy credentials. Unverified objects remain unknown.
                ct.ThrowIfCancellationRequested();
            }
        }
        ct.ThrowIfCancellationRequested();
        return (tables, views);
    }
}
