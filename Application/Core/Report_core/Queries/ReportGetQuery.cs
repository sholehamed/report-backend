using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public record ReportGetQueryQuery(Guid GUID) : IRequest<ReportGetQueryDTO>;

public record ReportGetQueryDTO : IMapFrom<Report>
{
    [PropConfig("کوری")] public string Query { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public List<DapperParam> Parameters { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public bool RequiresOrgLocation { get; set; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportGetQueryDTO>();
    }
}

public class
    ReportGetQueryQueryHandler : IRequestHandler<ReportGetQueryQuery, ReportGetQueryDTO>
{
    private ReportService ReportService;
    private readonly SqlSourceMetadata metadata;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportGetQueryQueryHandler(ReportService ReportService, SqlSourceMetadata metadata, Application.Core.Permission_core.ReportFieldPolicy policy)
    {
        this.ReportService = ReportService;
        this.metadata = metadata;
        this.policy = policy;
    }

    public async Task<ReportGetQueryDTO> Handle(ReportGetQueryQuery request,
        CancellationToken cancellationToken)
    {
        await policy.ValidateReport(request.GUID,cancellationToken);
        ReportGetQueryDTO ReportGetQueryDTO = new ReportGetQueryDTO();
        List<ReportTable> reportTables = await ReportService.db.ReportTable
            .Include(a => a.ChildTable).ThenInclude(table => table.SqlDatabase)
            .Include(a => a.ParentTable).ThenInclude(table => table.SqlDatabase)
            .Where(table => table.ReportGUID == request.GUID).OrderBy(table => table.Level).ThenBy(table => table.GUID).ToListAsync(cancellationToken);

        StringBuilder stringBuilder = new StringBuilder();

        Report? report = await ReportService.Table.Include(a => a.TargetTable).ThenInclude(a => a.SqlDatabase)
            .FirstOrDefaultAsync(a => a.GUID == request.GUID, cancellationToken);
        if (report?.TargetTable == null) throw new ServiceExeption("گزارش یا جدول مبنا یافت نشد.");
        string TargetTableAlias = report.TargetTable.EnName;
        static SourceReference Reference(Table table) => new(table.SqlDatabase.EnName,table.Schema,table.EnName);
        var references = reportTables.Select(t => Reference(t.ParentTable)).Prepend(Reference(report.TargetTable));
        var sources = await metadata.ReadAsync(references,cancellationToken);
        ReportGetQueryDTO.RequiresOrgLocation = sources.Values.Any(s => s.RequiresOrgLocation);
        var rootPredicates = SqlSourceMetadata.Predicates(sources[Reference(report.TargetTable)],TargetTableAlias).ToList();

        stringBuilder.AppendLine($"select @@Fields from {GetTableName(report.TargetTable)} as {QuoteIdentifier(TargetTableAlias)}");

        var allActiveFields = await ReportService.db.ReportField.Include(a => a.Field)
            .Where(a => a.ReportGUID == request.GUID && a.IsActive == true)
            .OrderBy(a => a.Gorder).ThenBy(a => a.GUID).ToListAsync(cancellationToken);
        var reportFields = allActiveFields.Where(a => a.ReportTableGUID == null).ToList();

        List<string> FieldsQuery = new List<string>();
        if (reportFields.Count > 0)
        {
            FieldsQuery.Add(string.Join(",",
                reportFields.Select(a =>
                    $"{QuoteIdentifier(TargetTableAlias)}.{QuoteIdentifier(a.Field.EnName)} as {QuoteIdentifier(report.TargetTable.EnName + "_" + a.Field.EnName)}")));
        }

        var knownAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TargetTableAlias };
        foreach (ReportTable reportTable in reportTables)
        {
            var reportTableFields = allActiveFields.Where(a => a.ReportTableGUID == reportTable.GUID).ToList();

            if (reportTableFields.Any())
            {
                FieldsQuery.Add(string.Join(",",
                    reportTableFields.Select(a =>
                        $"{QuoteIdentifier(reportTable.ParentTableAlias)}.{QuoteIdentifier(a.Field.EnName)} as {QuoteIdentifier(reportTable.ParentTableAlias + "_" + a.Field.EnName)}")));
            }

            var childAlias = string.IsNullOrWhiteSpace(reportTable.ChildTableAlias) && reportTable.ChildTableGUID == report.TargetTableGUID
                ? TargetTableAlias : reportTable.ChildTableAlias;
            if (!knownAliases.Contains(childAlias) || !knownAliases.Add(reportTable.ParentTableAlias))
                throw new ServiceExeption("مسیر ارتباط جداول گزارش معتبر نیست.");
            var joinPredicates = SqlSourceMetadata.Predicates(sources[Reference(reportTable.ParentTable)],reportTable.ParentTableAlias);
            stringBuilder.AppendLine(
                $"join {GetTableName(reportTable.ParentTable)} as {QuoteIdentifier(reportTable.ParentTableAlias)} on {QuoteIdentifier(reportTable.ParentTableAlias)}.{QuoteIdentifier(reportTable.ParentColumnName)}={QuoteIdentifier(childAlias)}.{QuoteIdentifier(reportTable.ChildColumnName)}" + (joinPredicates.Count == 0 ? "" : " AND " + string.Join(" AND ",joinPredicates)));
        }


        if (FieldsQuery.Count == 0) throw new ServiceExeption("حداقل یک فیلد برای گزارش انتخاب کنید.");
        string fields = string.Join(",", FieldsQuery.Select(a => "\r\n" + a + "\r\n"));

        var userWhere = GetWhere(request.GUID,ReportGetQueryDTO.Parameters);
        if (!string.IsNullOrWhiteSpace(userWhere)) rootPredicates.Add(userWhere);
        if (rootPredicates.Count > 0) stringBuilder.AppendLine("where " + string.Join(" AND ",rootPredicates));
        ReportGetQueryDTO.Query = stringBuilder.ToString();

        ReportGetQueryDTO.Query = ReportGetQueryDTO.Query.Replace("@@Fields", fields);


        return ReportGetQueryDTO;
    }


    private string GetWhere(Guid ReportGUID,List<DapperParam> parameters)
    {
        ConditionGroup? FirstGroup =
            ReportService.db.ConditionGroup.FirstOrDefault(a => a.ReportGUID == ReportGUID && a.Level == 1);
        if (FirstGroup == null)
        {
            return "";
        }

        string Query = SetConditionGroupWhere(FirstGroup,parameters);

        if (!string.IsNullOrEmpty(Query))
        {
            return Query;
        }

        return "";
    }

    private string SetConditionGroupWhere(ConditionGroup ConditionGroup,List<DapperParam> parameters)
    {
        List<ConditionGroup> _conditionGroups = ReportService.db.ConditionGroup
            .Include(a => a.TargetField).ThenInclude(a => a.Report).ThenInclude(a => a.TargetTable)
            .Include(a => a.TargetField).ThenInclude(a => a.ReportTable)
            .Include(a => a.TargetField).ThenInclude(a => a.Field)
            .Include(a => a.Operator)
            .Where(a => a.PConditionGroupGUID == ConditionGroup.GUID && a.ReportGUID == ConditionGroup.ReportGUID).OrderBy(a => a.IsGroup).ToList();

        if (_conditionGroups.Any() == false)
        {
            return "";
        }

        List<string> Conditions = new List<string>();

        foreach (var _conditionGroup in _conditionGroups)
        {
            if (_conditionGroup.IsGroup)
            {
                string _q = SetConditionGroupWhere(_conditionGroup,parameters);
                if (!string.IsNullOrWhiteSpace(_q))
                {
                    Conditions.Add(_q);
                }
            }
            else
            {
                Conditions.Add(GetCondition(_conditionGroup,parameters));
            }
        }

        string Query = string.Join((ConditionGroup.ConditionCombinationType == 1 ? " AND " : " OR "), Conditions);

        if (!string.IsNullOrWhiteSpace(Query))
        {
            return "(" + Query + ")";
        }
        else
        {
            return "";
        }
    }

    private string GetCondition(ConditionGroup conditionGroup,List<DapperParam> parameters)
    {
        string FieldName = "";

        if (conditionGroup.TargetField.ReportTableGUID != null)
        {
            FieldName = QuoteIdentifier(conditionGroup.TargetField.ReportTable.ParentTableAlias) + "." +
                        QuoteIdentifier(conditionGroup.TargetField.Field.EnName);
        }
        else
        {
            FieldName = QuoteIdentifier(conditionGroup.TargetField.Report.TargetTable.EnName) + "." +
                        QuoteIdentifier(conditionGroup.TargetField.Field.EnName);
        }

        var value = conditionGroup.TargetValue;
        var op = conditionGroup.Operator?.Gkey ?? 0;
        return ReportConditionSql.Build(FieldName,op,value,parameters);
    }

    private static string QuoteIdentifier(string identifier)
    {
        if (string.IsNullOrWhiteSpace(identifier) || identifier.Length > 128)
            throw new ServiceExeption("نام جدول یا ستون معتبر نیست.");
        return "[" + identifier.Replace("]", "]]") + "]";
    }

    private string GetTableName(Table Table)
    {
        return
            $"{QuoteIdentifier(Table.SqlDatabase.EnName)}.{QuoteIdentifier(Table.Schema)}.{QuoteIdentifier(Table.EnName)}";
    }
}