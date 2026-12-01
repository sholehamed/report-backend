using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public record ReportGetQueryQuery(Guid GUID) : IRequest<ReportGetQueryDTO>;

public record ReportGetQueryDTO : IMapFrom<Report>
{
    [PropConfig("کوری")] public string Query { get; set; }


    public void Mapping(Profile profile)
    {
        profile.CreateMap<Report, ReportGetQueryDTO>();
    }
}

public class
    ReportGetQueryQueryHandler : IRequestHandler<ReportGetQueryQuery, ReportGetQueryDTO>
{
    private ReportService ReportService;

    public ReportGetQueryQueryHandler(ReportService ReportService)
    {
        this.ReportService = ReportService;
    }

    public async Task<ReportGetQueryDTO> Handle(ReportGetQueryQuery request,
        CancellationToken cancellationToken)
    {
        ReportGetQueryDTO ReportGetQueryDTO = new ReportGetQueryDTO();
        List<ReportTable> reportTables = ReportService.db.ReportTable
            .Include(a => a.ChildTable).ThenInclude(table => table.SqlDatabase)
            .Include(a => a.ParentTable).ThenInclude(table => table.SqlDatabase)
            .Where(table => table.ReportGUID == request.GUID).OrderBy(table => table.Level).ThenBy(table => table.GUID).ToList();

        StringBuilder stringBuilder = new StringBuilder();

        Report? report = await ReportService.Table.Include(a => a.TargetTable).ThenInclude(a => a.SqlDatabase)
            .FirstOrDefaultAsync(a => a.GUID == request.GUID, cancellationToken);
        if (report?.TargetTable == null) throw new ServiceExeption("گزارش یا جدول مبنا یافت نشد.");
        string TargetTableAlias = report.TargetTable.EnName;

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
            stringBuilder.AppendLine(
                $"join {GetTableName(reportTable.ParentTable)} as {QuoteIdentifier(reportTable.ParentTableAlias)} on {QuoteIdentifier(reportTable.ParentTableAlias)}.{QuoteIdentifier(reportTable.ParentColumnName)}={QuoteIdentifier(childAlias)}.{QuoteIdentifier(reportTable.ChildColumnName)}");
        }


        if (FieldsQuery.Count == 0) throw new ServiceExeption("حداقل یک فیلد برای گزارش انتخاب کنید.");
        string fields = string.Join(",", FieldsQuery.Select(a => "\r\n" + a + "\r\n"));

        stringBuilder.AppendLine(GetWhere(request.GUID));
        ReportGetQueryDTO.Query = stringBuilder.ToString();

        ReportGetQueryDTO.Query = ReportGetQueryDTO.Query.Replace("@@Fields", fields);


        return ReportGetQueryDTO;
    }


    private string GetWhere(Guid ReportGUID)
    {
        ConditionGroup? FirstGroup =
            ReportService.db.ConditionGroup.FirstOrDefault(a => a.ReportGUID == ReportGUID && a.Level == 1);
        if (FirstGroup == null)
        {
            return "";
        }

        string Query = SetConditionGroupWhere(FirstGroup);

        if (!string.IsNullOrEmpty(Query))
        {
            return "where " + Query;
        }

        return "";
    }

    private string SetConditionGroupWhere(ConditionGroup ConditionGroup)
    {
        List<ConditionGroup> _conditionGroups = ReportService.db.ConditionGroup
            .Include(a => a.TargetField).ThenInclude(a => a.Report).ThenInclude(a => a.TargetTable)
            .Include(a => a.TargetField).ThenInclude(a => a.ReportTable)
            .Include(a => a.TargetField).ThenInclude(a => a.Field)
            .Include(a => a.Operator)
            .Where(a => a.PConditionGroupGUID == ConditionGroup.GUID).OrderBy(a => a.IsGroup).ToList();

        if (_conditionGroups.Any() == false)
        {
            return "";
        }

        List<string> Conditions = new List<string>();

        foreach (var _conditionGroup in _conditionGroups)
        {
            if (_conditionGroup.IsGroup)
            {
                string _q = SetConditionGroupWhere(_conditionGroup);
                if (!string.IsNullOrWhiteSpace(_q))
                {
                    Conditions.Add(_q);
                }
            }
            else
            {
                Conditions.Add(GetCondition(_conditionGroup));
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

    private string GetCondition(ConditionGroup conditionGroup)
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

        string Operator = "";
        string Value = conditionGroup.TargetValue;
        switch (conditionGroup.Operator.Gkey)
        {
            case 1:
            {
                Operator = "=";
                break;
            }
            case 2:
            {
                Operator = "<>";
                break;
            }
            case 3:
            {
                Operator = ">";
                break;
            }
            case 4:
            {
                Operator = "<";
                break;
            }
            case 5:
            {
                Operator = ">=";
                break;
            }
            case 6:
            {
                Operator = "<=";
                break;
            }
            case 7:
            {
                Operator = "like";
                Value="N'"+Value+"%'";
                break;
            }
            case 8:
            {
                Operator = "like";
                Value="N'%"+Value+"'";
                break;
            }
            case 9:
            {
                Operator = "like";
                Value="N'%"+Value+"%'";
                break;
            }
        }

        string query = $" {FieldName} {Operator} {Value} ";

        return query;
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