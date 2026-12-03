using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record AggregateCondition(string Operator,List<string> Values);
public sealed record ResultSort(string Alias,string Direction);

public static class ReportResultRules
{
    public static void Validate(IReadOnlyList<OutputColumnDefinition> definitions)
    {
        var ranks=new HashSet<int>();
        foreach(var c in definitions)
        {
            if(c.SortDirection==null)
            {
                if(c.SortPriority.HasValue)throw new ServiceExeption("اولویت مرتب‌سازی بدون جهت معتبر نیست.");
            }
            else if(c.SortDirection is not ("asc" or "desc")||c.SortPriority is not int rank||rank<1||rank>500||!ranks.Add(rank))
                throw new ServiceExeption("جهت یا اولویت مرتب‌سازی معتبر نیست؛ اولویت‌ها باید مستقل باشند.");
            if(c.AggregateConditions?.Count>20)throw new ServiceExeption("حداکثر ۲۰ شرط برای هر محاسبه مجاز است.");
        }
    }
    public static void GuardHiddenConditions(IReadOnlyList<OutputColumnDefinition>? saved,IEnumerable<OutputColumnDefinition> visible)
    {
        if(saved==null)return;
        var ids=visible.Select(c=>c.Guid).ToHashSet();
        if(saved.Any(c=>!ids.Contains(c.Guid)&&c.AggregateConditions?.Count>0))
            throw new ServiceExeption("یکی از شروط ثابت محاسبات خارج از دسترسی نقش جاری است.");
    }
    public static (string Having,List<ResultSort> Sort) Compile(IReadOnlyList<OutputColumnDefinition> definitions,IReadOnlyList<OutputSqlColumn> columns,List<DapperParam> parameters)
    {
        Validate(definitions);
        if(definitions.Count!=columns.Count)throw new ServiceExeption("ساختار محاسبات گزارش معتبر نیست.");
        var pairs=definitions.Zip(columns).ToList();
        var conditions=new List<string>();
        foreach(var (definition,column) in pairs)
        {
            foreach(var condition in definition.AggregateConditions??new())
            {
                if(condition==null||!column.Aggregate||condition.Operator is not ("eq" or "ne" or "gt" or "gte" or "lt" or "lte" or "between" or "isNull" or "isNotNull")||condition.Values==null)
                    throw new ServiceExeption("شرط محاسبه تجمیعی معتبر نیست.");
                // Use the compiled aggregate expression and its actual result type (COUNT is numeric even for text fields).
                if(condition.Operator is not ("isNull" or "isNotNull")&& !column.IsNumeric)
                    throw new ServiceExeption("در این نسخه شرط مقداری فقط برای محاسبات عددی مجاز است.");
                conditions.Add(ReportFilterSql.Predicate(new FilterBinding(column.Expression,column.IsNumeric?106:column.ResultType),condition.Operator,condition.Values,parameters));
            }
        }
        var sort=new List<ResultSort>();
        foreach(var (definition,column) in pairs.Where(p=>p.First.SortDirection!=null).OrderBy(p=>p.First.SortPriority))
        {
            if(!column.Sortable)throw new ServiceExeption("این ستون قابل مرتب‌سازی نیست.");
            sort.Add(new(column.Alias,definition.SortDirection!));
        }
        return(conditions.Count==0?"":"HAVING "+string.Join(" AND ",conditions),sort);
    }
    public static string OrderBy(IReadOnlyList<ResultSort>? sort,string? sourceAlias=null)
    {
        if(sort==null||sort.Count==0)return "";
        var prefix=sourceAlias==null?"":SqlSourceMetadata.Quote(sourceAlias)+".";
        return string.Join(", ",sort.Select(s=>prefix+SqlSourceMetadata.Quote(s.Alias)+" "+(s.Direction switch{"asc"=>"ASC","desc"=>"DESC",_=>throw new ServiceExeption("جهت مرتب‌سازی معتبر نیست.")})));
    }
    public static string OrderClause(IReadOnlyList<ResultSort>? sort,string? sourceAlias=null)
    {
        var order=OrderBy(sort,sourceAlias);return order.Length==0?"":" ORDER BY "+order;
    }
}
