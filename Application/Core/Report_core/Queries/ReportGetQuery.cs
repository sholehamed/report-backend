using System.Text;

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
            .Where(table => table.ReportGUID == request.GUID).OrderBy(table => table.Level).ToList();

        StringBuilder stringBuilder = new StringBuilder();

        var t = ReportService.Table.Include(a => a.TargetTable).ThenInclude(a => a.SqlDatabase).Where(x=>x.GUID==request.GUID).ToQueryString();
        Report report = ReportService.Table.Include(a => a.TargetTable).ThenInclude(a => a.SqlDatabase)
            .FirstOrDefault(a => a.GUID == request.GUID);
        string TargetTableAlias = GetTableName(report.TargetTable);

        stringBuilder.AppendLine($"select @@Fields from {TargetTableAlias}");

        List<ReportField> reportFields = ReportService.db.ReportField.Include(a => a.Field)
            .Where(a => a.ReportGUID == request.GUID && a.ReportTableGUID == null && a.IsActive == true).ToList();

        List<string> FieldsQuery = new List<string>();
        if (reportFields.Count > 0)
        {
            FieldsQuery.Add(string.Join(",",
                reportFields.Select(a =>
                    $"{TargetTableAlias}.[{a.Field.EnName}] {report.TargetTable.EnName}_{a.Field.EnName}")));
        }

        foreach (ReportTable reportTable in reportTables)
        {
            List<ReportField> reportTableFields = ReportService.db.ReportField.Include(a => a.Field)
                .Where(a => a.ReportGUID == request.GUID && a.ReportTableGUID == reportTable.GUID && a.IsActive == true)
                .ToList();

            if (reportTableFields.Any())
            {
                FieldsQuery.Add(string.Join(",",
                    reportTableFields.Select(a =>
                        $"[{reportTable.ParentTableAlias}].[{a.Field.EnName}] {reportTable.ParentTableAlias}_{a.Field.EnName}")));
            }

            stringBuilder.AppendLine(
                $"join {GetTableName(reportTable.ParentTable)} as [{reportTable.ParentTableAlias}] on [{reportTable.ParentTableAlias}].[{reportTable.ParentColumnName}]=[{((reportTable.Level == 1) ? TargetTableAlias : reportTable.ChildTableAlias)}].[{reportTable.ChildColumnName}]");
        }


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
            FieldName = "[" + conditionGroup.TargetField.ReportTable.ParentTableAlias + "].[" +
                        conditionGroup.TargetField.Field.EnName + "]";
        }
        else
        {
            FieldName = "[" + conditionGroup.TargetField.Report.TargetTable.EnName + "].[" +
                        conditionGroup.TargetField.Field.EnName + "]";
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

    private string GetTableName(Table Table)
    {
        return
            $"[{Table.SqlDatabase.EnName}].[{Table.Schema}].[{Table.EnName}]";
    }
}