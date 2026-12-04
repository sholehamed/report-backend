using System.Globalization;
using System.Text.Json;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record CaseBranch(string Operator,string? Value,string Then);
public sealed record FieldCase(IReadOnlyList<CaseBranch> Branches,string Else);
public sealed record OutputSettings(string? Mode,string? Label,FieldCase? Case);
public sealed record OutputSqlColumn(string Alias,string Label,string Expression,bool Aggregate,bool GroupRequested,bool Groupable,bool IsNumeric=false,int ResultType=0,bool Sortable=true);

public static class ReportOutputSql
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);
    private static readonly HashSet<int> Numeric = new(){48,52,56,59,60,62,106,108,122,127};
    private static readonly HashSet<int> Text = new(){167,175,231,239};
    private static readonly HashSet<int> Dates = new(){40,42,43,58,61};
    private static readonly HashSet<int> Comparable = new(Numeric.Concat(Text).Concat(Dates).Concat(new[]{36,41,104,165,173,189}));
    public static FieldCase? ReadCase(string? json) => string.IsNullOrWhiteSpace(json) ? null :
        JsonSerializer.Deserialize<FieldCase>(json,JsonOptions) ?? throw new ServiceExeption("ساختار CASE معتبر نیست.");
    public static string? WriteCase(FieldCase? value) => value is null ? null : JsonSerializer.Serialize(value,JsonOptions);

    public static void ValidateTransformations(OutputColumnDefinition definition)
    {
        if(definition.Transformations is not {Count:>0} steps)return;
        if(steps.Count>ReportExpressionSql.MaxSteps||definition.Mode is "formula" or "countRows"||definition.CaseDefinition!=null)
            throw new ServiceExeption("تبدیل مقدار با فرمول پیشرفته، مقدار شرطی یا شمارش همه ردیف‌ها قابل ترکیب نیست.");
    }

    // One entry point for both saving and executing an explicit output definition.
    public static OutputSqlColumn BuildDefinition(OutputColumnDefinition definition,string sourceAlias,string physicalName,
        string alias,string defaultLabel,int type,Func<Guid,FilterBinding> bind,List<DapperParam> parameters)
    {
        ValidateTransformations(definition);
        if(definition.Mode=="formula")return ReportFormulaSql.Build(definition,alias,defaultLabel,bind,parameters);
        var settings=new OutputSettings(definition.Mode,definition.Label,definition.CaseDefinition);
        if(definition.Transformations is not {Count:>0})
            return Build(sourceAlias,physicalName,alias,defaultLabel,type,settings,parameters);
        var input=new FilterBinding(SqlSourceMetadata.Quote(sourceAlias)+"."+SqlSourceMetadata.Quote(physicalName),type);
        var operand=ReportExpressionSql.Apply(input,definition.Transformations,parameters);
        return BuildOperand(operand,alias,defaultLabel,settings,parameters);
    }

    public static OutputSqlColumn Build(string sourceAlias,string physicalName,string alias,string defaultLabel,
        int type,OutputSettings settings,List<DapperParam> parameters)
    => BuildOperand(new(SqlSourceMetadata.Quote(sourceAlias)+"."+SqlSourceMetadata.Quote(physicalName),type),
            alias,defaultLabel,settings,parameters);

    private static OutputSqlColumn BuildOperand(FilterBinding operand,string alias,string defaultLabel,
        OutputSettings settings,List<DapperParam> parameters)
    {
        var type=operand.SqlType;
        var mode = string.IsNullOrWhiteSpace(settings.Mode) ? "raw" : settings.Mode;
        if (settings.Label?.Trim().Length>256) throw new ServiceExeption("عنوان ستون حداکثر ۲۵۶ کاراکتر است.");
        var label=string.IsNullOrWhiteSpace(settings.Label)?defaultLabel:settings.Label.Trim();
        var expression=operand.Sql;
        SqlSourceMetadata.Quote(alias);
        if (mode=="countRows" && settings.Case!=null) throw new ServiceExeption("شمارش همه ردیف‌ها با CASE قابل ترکیب نیست.");
        if (settings.Case is { } definition)
        {
            expression=BuildCase(expression,type,definition,parameters);
            type=231; // CASE returns Unicode text.
        }
        var aggregate = mode is "sum" or "avg" or "count" or "countDistinct" or "countRows" or "min" or "max";
        if(mode is "sum" or "avg")
        {
            if(!Numeric.Contains(type)) throw new ServiceExeption("SUM و AVG فقط برای فیلد عددی بدون CASE متنی مجاز هستند.");
            // Avoid integer SUM overflow and integer AVG truncation; preserve other SQL numeric types.
            var aggregateOperand=type is 48 or 52 or 56 or 127
                ? (mode=="avg"?$"CAST({expression} AS decimal(38,6))":$"CAST({expression} AS decimal(38,0))") : expression;
            expression=(mode=="sum"?"SUM":"AVG")+"("+aggregateOperand+")";
        }
        else if(mode=="countRows") expression="COUNT_BIG(*)";
        else if(mode=="count") expression="COUNT_BIG("+expression+")";
        else if(mode=="countDistinct")
        {
            if(!Comparable.Contains(type)) throw new ServiceExeption("نوع فیلد برای شمارش یکتا مناسب نیست.");
            expression="COUNT_BIG(DISTINCT "+expression+")";
        }
        else if(mode is "min" or "max")
        {
            if(!Numeric.Contains(type) && !Text.Contains(type) && !Dates.Contains(type) && type!=41 && type!=36)
                throw new ServiceExeption("نوع فیلد برای MIN یا MAX مناسب نیست.");
            expression=(mode=="min"?"MIN":"MAX")+"("+expression+")";
        }
        else if(mode!="raw" && mode!="group") throw new ServiceExeption("نوع محاسبه معتبر نیست.");
        var numeric=mode is "count" or "countDistinct" or "countRows" or "sum" or "avg" || Numeric.Contains(type);
        var resultType=mode is "count" or "countDistinct" or "countRows"?127:mode is "sum" or "avg"?106:type;
        return new OutputSqlColumn(alias,label,expression,aggregate,mode=="group",Comparable.Contains(type),numeric,resultType,
            aggregate||Comparable.Contains(type));
    }

    public static (string Select,string GroupBy) Compose(IReadOnlyList<OutputSqlColumn> columns)
    {
        if(columns.Count==0) throw new ServiceExeption("حداقل یک ستون خروجی انتخاب کنید.");
        if(columns.Select(c=>c.Alias).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=columns.Count ||
           columns.Any(c=>c.Alias.Equals("rn",StringComparison.OrdinalIgnoreCase)))
            throw new ServiceExeption("نام ستون خروجی تکراری یا رزروشده است.");
        var grouped=columns.Any(c=>c.Aggregate||c.GroupRequested);
        var dimensions=columns.Where(c=>!c.Aggregate).ToList();
        if(grouped && dimensions.Any(c=>!c.Groupable))
            throw new ServiceExeption("یک یا چند ستون غیرتجمیعی از نوع قابل گروه‌بندی نیستند.");
        return (string.Join(",\n",columns.Select(c=>c.Expression+" AS "+SqlSourceMetadata.Quote(c.Alias))),
            grouped && dimensions.Count>0 ? "GROUP BY "+string.Join(",\n",dimensions.Select(c=>c.Expression).Distinct()) : "");
    }

    private static string BuildCase(string field,int type,FieldCase definition,List<DapperParam> parameters)
    {
        if(definition.Branches==null || definition.Branches.Count<1 || definition.Branches.Count>20 ||
           definition.Else==null || definition.Else.Length>256)
            throw new ServiceExeption("CASE باید یک تا ۲۰ شرط و مقدار ELSE معتبر داشته باشد.");
        var pieces=new List<string>();
        foreach(var branch in definition.Branches)
        {
            if(branch==null || branch.Then==null || branch.Then.Length>256)throw new ServiceExeption("مقدار THEN معتبر نیست.");
            string predicate;
            if(branch.Operator is "isNull" or "isNotNull") predicate=field+(branch.Operator=="isNull"?" IS NULL":" IS NOT NULL");
            else
            {
                var op=branch.Operator switch {"eq"=>"=","ne"=>"<>","gt"=>">","gte"=>">=","lt"=>"<","lte"=>"<=",_=>throw new ServiceExeption("عملگر CASE معتبر نیست.")};
                if(branch.Operator is not ("eq" or "ne") && !Numeric.Contains(type) && !Dates.Contains(type))
                    throw new ServiceExeption("مقایسه ترتیبی CASE فقط برای مقدار عددی یا تاریخ مجاز است.");
                predicate=field+" "+op+" "+Parameter(Parse(type,branch.Value),parameters);
            }
            pieces.Add("WHEN "+predicate+" THEN "+Parameter(branch.Then,parameters));
        }
        return "CASE "+string.Join(" ",pieces)+" ELSE "+Parameter(definition.Else,parameters)+" END";
    }

    private static string Parameter(object value,List<DapperParam> parameters)
    {
        if(parameters.Count>=1800)throw new ServiceExeption("تعداد پارامترهای گزارش بیش از حد مجاز است.");
        var name="outputCase"+parameters.Count;
        parameters.Add(new DapperParam(name,value));
        return "@"+name;
    }

    private static object Parse(int type,string? value)
    {
        if(value==null || value.Length>256) throw new ServiceExeption("مقدار مقایسه CASE معتبر نیست.");
        if(Text.Contains(type))return value;
        if(type is 48 or 52 or 56 or 127 && long.TryParse(value,NumberStyles.Integer,CultureInfo.InvariantCulture,out var integer))return integer;
        if(type is 59 or 62 && double.TryParse(value,NumberStyles.Float,CultureInfo.InvariantCulture,out var floating) && double.IsFinite(floating))return floating;
        if(type is 60 or 106 or 108 or 122 && decimal.TryParse(value,NumberStyles.Number,CultureInfo.InvariantCulture,out var number))return number;
        if(type==104 && (value=="0" || value=="1" || bool.TryParse(value,out _)))return value=="1" || value.Equals("true",StringComparison.OrdinalIgnoreCase);
        if(type==36 && Guid.TryParse(value,out var guid))return guid;
        if(type==43 && DateTimeOffset.TryParseExact(value,new[]{"yyyy-MM-dd'T'HH:mm:sszzz","yyyy-MM-dd'T'HH:mm:ss.FFFFFFFzzz"},CultureInfo.InvariantCulture,DateTimeStyles.None,out var dto))return dto;
        if(type!=43 && Dates.Contains(type) && DateTime.TryParseExact(value,new[]{"yyyy-MM-dd","yyyy-MM-dd'T'HH:mm:ss","yyyy-MM-dd'T'HH:mm:ss.FFFFFFF"},CultureInfo.InvariantCulture,DateTimeStyles.None,out var date))return date;
        throw new ServiceExeption("نوع یا مقدار مقایسه CASE معتبر نیست. اعداد انگلیسی و تاریخ ISO وارد کنید.");
    }
}
