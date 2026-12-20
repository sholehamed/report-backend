using System.Text;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public record ReportGetQueryQuery(Guid GUID,IReadOnlyList<RuntimeValue>? Filters=null,LookupProjection? Lookup=null) : IRequest<ReportGetQueryDTO>;

public record ReportGetQueryDTO : IMapFrom<Report>
{
    [PropConfig("کوری")] public string Query { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public List<DapperParam> Parameters { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public bool RequiresOrgLocation { get; set; }
    [System.Text.Json.Serialization.JsonIgnore] public List<TableConfig> Columns { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public List<ResultSort> Sort { get; } = new();
    [System.Text.Json.Serialization.JsonIgnore] public LegacyPivotRequest? SavedPivot {get;set;}
    [System.Text.Json.Serialization.JsonIgnore] public bool PivotConfigured {get;set;}
    [System.Text.Json.Serialization.JsonIgnore] public string? PivotRevision {get;set;}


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
    private readonly ReportFilterService filters;
    private readonly RelatedSelectionService related;
    private readonly Application.Core.Permission_core.ReportFieldPolicy policy;

    public ReportGetQueryQueryHandler(ReportService ReportService, SqlSourceMetadata metadata, Application.Core.Permission_core.ReportFieldPolicy policy,ReportFilterService filters,RelatedSelectionService related)
    {
        this.ReportService = ReportService;
        this.metadata = metadata;
        this.policy = policy;
        this.filters=filters;
        this.related=related;
    }

    public async Task<ReportGetQueryDTO> Handle(ReportGetQueryQuery request,
        CancellationToken cancellationToken)
    {
        ReportGetQueryDTO ReportGetQueryDTO = new ReportGetQueryDTO();
        List<ReportTable> reportTables = await ReportService.db.ReportTable
            .Include(a => a.ChildTable).ThenInclude(table => table.SqlDatabase)
            .Include(a => a.ParentTable).ThenInclude(table => table.SqlDatabase)
            .Where(table => table.ReportGUID == request.GUID).OrderBy(table => table.Level).ThenBy(table => table.GUID).ToListAsync(cancellationToken);

        StringBuilder stringBuilder = new StringBuilder();

        Report? report = await ReportService.Table.Include(a => a.TargetTable).ThenInclude(a => a.SqlDatabase)
            .FirstOrDefaultAsync(a => a.GUID == request.GUID, cancellationToken);
        if (report?.TargetTable == null) throw new ServiceExeption("گزارش یا جدول مبنا یافت نشد.");
        var explicitColumns=OutputColumnDocument.Read(report.OutputColumnsJson);
        var explicitIds=explicitColumns?.SelectMany(ReportFormulaSql.Dependencies).Distinct().ToArray();
        // Execute only the intersection of saved output fields and current role grants.
        var lookupIds=request.Lookup==null?Array.Empty<Guid>():new[]{request.Lookup.ValueFieldGuid,request.Lookup.LabelFieldGuid}.Distinct().ToArray();
        var fieldQuery=policy.VisibleReportFields(policy.Role).AsNoTracking().Include(a=>a.Field).Where(a=>a.ReportGUID==request.GUID);
        var allFields=await (explicitIds==null?fieldQuery.Where(f=>f.IsActive||lookupIds.Contains(f.GUID)):fieldQuery.Where(f=>explicitIds.Contains(f.GUID)||lookupIds.Contains(f.GUID)))
            .OrderBy(f=>f.Gorder).ThenBy(f=>f.GUID).ToListAsync(cancellationToken);
        var fieldMap=allFields.ToDictionary(f=>f.GUID);
        var definitions=explicitColumns==null?OutputColumnDocument.Legacy(allFields):ReportOutputVisibility.Select(explicitColumns,fieldMap.Keys);
        ReportResultRules.GuardHiddenConditions(explicitColumns,definitions);
        if(definitions.Count==0)throw new ServiceExeption("هیچ ستون خروجی مجازی برای نقش جاری وجود ندارد.");
        await policy.ValidateReport(request.GUID,cancellationToken,definitions.SelectMany(ReportFormulaSql.Dependencies).Concat(lookupIds).Distinct().ToArray(),report.FilterDesignJson==null);
        string TargetTableAlias = report.TargetTable.EnName;
        static SourceReference Reference(Table table) => new(table.SqlDatabase.EnName,table.Schema,table.EnName);
        var references = reportTables.Select(t => Reference(t.ParentTable)).Prepend(Reference(report.TargetTable));
        var sources = await metadata.ReadAsync(references,cancellationToken);
        // Settings are per registered source, not per physical table. Resolve once for all source instances.
        var policies=reportTables.Select(t=>t.ParentTable).Prepend(report.TargetTable).DistinctBy(t=>t.GUID)
            .ToDictionary(t=>t.GUID,t=>SqlSourceMetadata.ResolveFilters(sources[Reference(t)],t));
        ReportGetQueryDTO.RequiresOrgLocation = policies.Values.Any(p=>p.RequiresOrgLocation);
        var rootPredicates = policies[report.TargetTable.GUID].Predicates(TargetTableAlias).ToList();

        stringBuilder.AppendLine($"select @@Fields from {GetTableName(report.TargetTable)} as {QuoteIdentifier(TargetTableAlias)}");

        var byJoin=reportTables.ToDictionary(t=>t.GUID);
        var outputColumns=new List<OutputSqlColumn>();
        (ReportField Field,string Alias,int Type) Resolve(Guid fieldId)
        {
            if(!fieldMap.TryGetValue(fieldId,out var field))throw new ServiceExeption("فیلد مبنای ستون خروجی یافت نشد.");
            var sourceTable=field.ReportTableGUID is Guid joinId ? byJoin[joinId].ParentTable : report.TargetTable;
            var alias=field.ReportTableGUID is Guid id ? byJoin[id].ParentTableAlias : TargetTableAlias;
            var column=sources[Reference(sourceTable)].Columns.FirstOrDefault(c=>c.ColumnName==field.Field.EnName)
                ??throw new ServiceExeption("ستون خروجی در منبع SQL یافت نشد.");
            return (field,alias,column.SystemTypeId);
        }
        FilterBinding Bind(Guid id){var r=Resolve(id);return new(SqlSourceMetadata.Quote(r.Alias)+"."+SqlSourceMetadata.Quote(r.Field.Field.EnName),r.Type);}
        foreach(var definition in definitions)
        {
            var r=Resolve(definition.ReportFieldGuid);
            var outputAlias=explicitColumns==null?r.Alias+"_"+r.Field.Field.EnName:OutputColumnDocument.Alias(definition.Guid);
            outputColumns.Add(ReportOutputSql.BuildDefinition(definition,r.Alias,r.Field.Field.EnName,outputAlias,r.Field.Field.Name,r.Type,Bind,ReportGetQueryDTO.Parameters));
        }
        var output=ReportOutputSql.Compose(outputColumns);
        ReportGetQueryDTO.Columns.AddRange(outputColumns.Select((col,i)=>new TableConfig{Name=col.Alias,PersianName=col.Label,FilterTypeBy=0,OutputGuid=definitions[i].Guid,IsNumeric=col.IsNumeric}));
        var designerSettings=DesignerSettingsDocument.Read(report.DesignerSettingsJson);
        ReportGetQueryDTO.PivotConfigured=designerSettings.Pivot!=null;
        ReportGetQueryDTO.SavedPivot=LegacyReportPivot.Visible(ReportGetQueryDTO.Columns,designerSettings.Pivot);
        ReportGetQueryDTO.PivotRevision=DesignerSettingsDocument.Revision(report.DesignerSettingsJson);
        var selections=designerSettings.RelatedSelections??new();
        if(selections.Any(p=>!byJoin.ContainsKey(p.Key)||p.Value==null))throw new ServiceExeption("تنظیمات انتخاب رکورد متعلق به رابطه معتبر نیست.");
        var relatedIds=selections.Values.SelectMany(RelatedSelectionSql.Dependencies).Distinct().ToArray();
        var relatedFields=await related.Fields(request.GUID,relatedIds,cancellationToken);
        if(relatedIds.Length>0)await policy.ValidateReport(request.GUID,cancellationToken,relatedIds,false);
        var aliasJoins=new Dictionary<string,Guid?>(StringComparer.OrdinalIgnoreCase){{TargetTableAlias,null}};
        var knownAliases = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { TargetTableAlias };
        foreach (ReportTable reportTable in reportTables)
        {
            var childAlias = string.IsNullOrWhiteSpace(reportTable.ChildTableAlias) && reportTable.ChildTableGUID == report.TargetTableGUID
                ? TargetTableAlias : reportTable.ChildTableAlias;
            if (!knownAliases.Contains(childAlias) || !knownAliases.Add(reportTable.ParentTableAlias))
                throw new ServiceExeption("مسیر ارتباط جداول گزارش معتبر نیست.");
            var joinPredicates = policies[reportTable.ParentTable.GUID].Predicates(reportTable.ParentTableAlias).ToList();
            if(!string.IsNullOrWhiteSpace(reportTable.JoinConditionsJson))
                joinPredicates.AddRange(JoinConditionSql.Compile(reportTable.JoinConditionsJson,sources[Reference(reportTable.ChildTable)],sources[Reference(reportTable.ParentTable)],childAlias,reportTable.ParentTableAlias,ReportGetQueryDTO.Parameters));
            if(selections.TryGetValue(reportTable.GUID,out var selection))
            {
                stringBuilder.AppendLine(RelatedSelectionSql.Build(DesignerSettingsDocument.Mode(designerSettings,reportTable.GUID),GetTableName(reportTable.ParentTable),
                    childAlias,reportTable.ParentTableAlias,reportTable.ChildColumnName,reportTable.ParentColumnName,
                    sources[Reference(reportTable.ChildTable)],sources[Reference(reportTable.ParentTable)],joinPredicates,selection,relatedFields,aliasJoins[childAlias],reportTable.GUID,ReportGetQueryDTO.Parameters));
            }
            else stringBuilder.AppendLine(
                $"{DesignerSettingsDocument.JoinKeyword(DesignerSettingsDocument.Mode(designerSettings,reportTable.GUID))} {GetTableName(reportTable.ParentTable)} as {QuoteIdentifier(reportTable.ParentTableAlias)} on {QuoteIdentifier(reportTable.ParentTableAlias)}.{QuoteIdentifier(reportTable.ParentColumnName)}={QuoteIdentifier(childAlias)}.{QuoteIdentifier(reportTable.ChildColumnName)}" + (joinPredicates.Count == 0 ? "" : " AND " + string.Join(" AND ",joinPredicates)));
            aliasJoins.Add(reportTable.ParentTableAlias,reportTable.GUID);
        }


        var runtimeWhere=await filters.Compile(report,request.Filters,ReportGetQueryDTO.Parameters,cancellationToken);
        var userWhere=report.FilterDesignJson==null?GetWhere(request.GUID,ReportGetQueryDTO.Parameters):runtimeWhere;
        if (!string.IsNullOrWhiteSpace(userWhere)) rootPredicates.Add(userWhere);
        if (rootPredicates.Count > 0) stringBuilder.AppendLine("where " + string.Join(" AND ",rootPredicates));
        if(request.Lookup is { } lookup)
        {
            ReportGetQueryDTO.Query=stringBuilder.ToString().Replace("@@Fields",ReportLookupSql.Projection(lookup,Bind,ReportGetQueryDTO.Parameters));
            if(ReportGetQueryDTO.Parameters.Count>2000)throw new ServiceExeption("تعداد پارامترهای گزارش بیش از حد مجاز است.");
            return ReportGetQueryDTO;
        }
        if (!string.IsNullOrEmpty(output.GroupBy)) stringBuilder.AppendLine(output.GroupBy);
        var resultRules=ReportResultRules.Compile(definitions,outputColumns,ReportGetQueryDTO.Parameters);
        if(resultRules.Having.Length>0)stringBuilder.AppendLine(resultRules.Having);
        ReportGetQueryDTO.Sort.AddRange(resultRules.Sort);
        if(ReportGetQueryDTO.Parameters.Count>2000)throw new ServiceExeption("تعداد پارامترهای گزارش بیش از حد مجاز است.");
        ReportGetQueryDTO.Query = stringBuilder.ToString();

        ReportGetQueryDTO.Query = ReportGetQueryDTO.Query.Replace("@@Fields", output.Select);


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