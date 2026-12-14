using Application.Common.Exceptions;
using Dapper;

namespace Application.Core.Report_core.Queries;

public sealed record SourceReference(string Database, string Schema, string Name);
public sealed class SourceColumn
{
    public string Schema { get; set; } = "";
    public string ObjectName { get; set; } = "";
    public string ObjectType { get; set; } = "";
    public string ColumnName { get; set; } = "";
    public string DataType { get; set; } = "";
    public int SystemTypeId { get; set; }
    public bool IsPrimaryKey { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? IsNullable { get; set; }
    // Internal physical metadata; semantic APIs expose only derived compatibility.
    [System.Text.Json.Serialization.JsonIgnore]
    public short? MaxLength { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public byte? Precision { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public byte? Scale { get; set; }
    [System.Text.Json.Serialization.JsonIgnore]
    public bool? LookupUnsupported { get; set; }
}
public sealed record RegisteredSourceField(Guid Guid, string ColumnName, string Label);
public sealed record SqlSourceInfo(string ObjectType, string Schema, string Name, IReadOnlyList<SourceColumn> Columns)
{
    public IReadOnlyList<RegisteredSourceField> RegisteredFields { get; init; } = Array.Empty<RegisteredSourceField>();
    public SourceColumn? OrgColumn => Columns.FirstOrDefault(c => c.ColumnName.Equals("OrgLocationGUID", StringComparison.OrdinalIgnoreCase));
    public SourceColumn? DeletedColumn => Columns.FirstOrDefault(c => c.ColumnName.Equals("IsDeleted", StringComparison.OrdinalIgnoreCase))
        ?? Columns.FirstOrDefault(c => c.ColumnName.Equals("IsDelete", StringComparison.OrdinalIgnoreCase));
    public string? OrgColumnName => OrgColumn?.ColumnName;
    public string? SoftDeleteColumnName => DeletedColumn?.ColumnName;
    public bool RequiresOrgLocation => OrgColumn != null;
}

public sealed class SqlSourceMetadata(DapperRepository repository)
{
    public static string Quote(string name)
    {
        if (string.IsNullOrWhiteSpace(name) || name.Length > 128)
            throw new ServiceExeption("نام منبع یا ستون معتبر نیست.");
        return "[" + name.Replace("]", "]]") + "]";
    }

    // One metadata request per catalog; only referenced source objects are read.
    public async Task<Dictionary<SourceReference, SqlSourceInfo>> ReadAsync(IEnumerable<SourceReference> references, CancellationToken ct)
    {
        var result = new Dictionary<SourceReference, SqlSourceInfo>();
        foreach (var catalog in references.Distinct().GroupBy(r => r.Database))
        {
            var db = Quote(catalog.Key);
            foreach (var chunk in catalog.Chunk(500))
            {
                var parameters = new DynamicParameters();
                var conditions = new List<string>();
                for (int i = 0; i < chunk.Length; i++)
                {
                    parameters.Add("schema" + i, chunk[i].Schema);
                    parameters.Add("name" + i, chunk[i].Name);
                    conditions.Add($"(s.name = @schema{i} AND o.name = @name{i})");
                }
                var sql = $"""
                    SELECT s.name AS [Schema], o.name AS ObjectName,
                      CASE WHEN o.type = 'V' THEN 'View' ELSE 'Table' END AS ObjectType,
                      c.name AS ColumnName, ty.name AS DataType, CONVERT(int,c.system_type_id) AS SystemTypeId,
                      c.is_nullable AS IsNullable,
                      c.max_length AS MaxLength, c.[precision] AS [Precision], c.scale AS Scale,
                      CAST(CASE WHEN c.is_computed=1 OR c.is_hidden=1 OR c.is_masked=1 OR c.encryption_type IS NOT NULL
                        OR c.user_type_id<>c.system_type_id THEN 1 ELSE 0 END AS bit) AS LookupUnsupported,
                      CAST(CASE WHEN EXISTS (
                        SELECT 1 FROM {db}.sys.indexes i
                        JOIN {db}.sys.index_columns ic ON i.object_id=ic.object_id AND i.index_id=ic.index_id
                        WHERE i.object_id=o.object_id AND i.is_primary_key=1 AND ic.column_id=c.column_id AND ic.key_ordinal>0
                      ) THEN 1 ELSE 0 END AS bit) AS IsPrimaryKey
                    FROM {db}.sys.objects o
                    JOIN {db}.sys.schemas s ON s.schema_id=o.schema_id
                    JOIN {db}.sys.columns c ON c.object_id=o.object_id
                    JOIN {db}.sys.types ty ON ty.user_type_id=c.user_type_id
                    WHERE o.type IN ('U','V') AND ({string.Join(" OR ",conditions)})
                    ORDER BY s.name,o.name,c.column_id;
                    """;
                var rows = (await repository.Connection.QueryAsync<SourceColumn>(new CommandDefinition(sql,parameters,cancellationToken:ct))).ToList();
                foreach (var source in chunk)
                {
                    var columns = rows.Where(r => r.Schema == source.Schema && r.ObjectName == source.Name).ToList();
                    if (columns.Count == 0)
                    {
                        // SQL Server catalog can be case-insensitive; prefer exact match then unambiguous fallback.
                        var matches = rows.Where(r => r.Schema.Equals(source.Schema,StringComparison.OrdinalIgnoreCase)
                            && r.ObjectName.Equals(source.Name,StringComparison.OrdinalIgnoreCase)).ToList();
                        if (matches.Select(r => (r.Schema,r.ObjectName)).Distinct().Count() == 1) columns = matches;
                    }
                    if (columns.Count == 0) throw new ServiceExeption($"منبع {source.Schema}.{source.Name} یافت نشد یا قابل مشاهده نیست.");
                    result[source] = new SqlSourceInfo(columns[0].ObjectType, columns[0].Schema,columns[0].ObjectName,columns);
                }
            }
        }
        return result;
    }

    public static IReadOnlyList<string> Predicates(SqlSourceInfo source,string alias)
        => new SourceFilterSettings(null,null,null,null).Resolve(source).Predicates(alias);

    public static ResolvedSourceFilters ResolveFilters(SqlSourceInfo source,Table table)
        => SourceFilterSettings.From(table).Resolve(source);
}
