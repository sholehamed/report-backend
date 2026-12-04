using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text;
using System.Security.Cryptography;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record FilterRule(Guid Guid,string Kind,string? Logic,Guid? FieldGuid,string? Operator,List<string>? Values,List<FilterRule>? Children,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null);
public sealed record FilterOption(string Value,string Label);
public sealed record RuntimeFilter(Guid Guid,Guid FieldGuid,string Label,string Control,string Operator,List<FilterOption> Options,Guid? LookupLabelFieldGuid=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null);
public sealed record RuntimeValue(Guid FilterGuid,List<string> Values);
public sealed record FilterDocument(FilterRule Root,List<RuntimeFilter> Filters);
public sealed record FilterField(Guid Guid,string Label,string Source,string EnName,string Type);
public sealed record FilterBinding(string Sql,int SqlType);
public static class ReportFilterSql
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public static FilterDocument Read(string json)
    {
        try{return JsonSerializer.Deserialize<FilterDocument>(json,Options)??throw new ServiceExeption("ساختار فیلتر نامعتبر است.");}
        catch(JsonException){throw new ServiceExeption("ساختار فیلتر نامعتبر است.");}
    }
    public static string Write(FilterDocument doc)=>JsonSerializer.Serialize(doc,Options);
    public static string Revision(string? json,FilterDocument doc)=>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes((json==null?"legacy:":"saved:")+(json??Write(doc)))));
    public static string Type(int type)=>type switch{
        48 or 52 or 56 or 59 or 60 or 62 or 106 or 108 or 122 or 127=>"number",
        167 or 175 or 231 or 239=>"text",
        40 or 42 or 58 or 61=>"date",36=>"guid",104=>"boolean",_=>"other"};
    public static List<Guid> FieldIds(FilterDocument doc)
    {
        if(doc.Root==null||doc.Root.Kind!="group"||doc.Filters==null||doc.Filters.Count>40)throw new ServiceExeption("ساختار شروط یا تعداد فیلترها معتبر نیست.");
        var fields=new List<Guid>();var nodeIds=new HashSet<Guid>();int count=0;
        void Visit(FilterRule n,int depth)
        {
            if(n==null||depth>6||++count>200||n.Guid==Guid.Empty||!nodeIds.Add(n.Guid))throw new ServiceExeption("حداکثر ۲۰۰ شرط و ۶ سطح گروه‌بندی مجاز است.");
            if(n.Kind=="group")
            {
                if(n.Logic is not ("and" or "or")||n.Children==null||n.Transformations?.Count>0)throw new ServiceExeption("گروه شرط معتبر نیست.");
                if(depth>0&&n.Children.Count==0)throw new ServiceExeption("گروه خالی را حذف یا تکمیل کنید.");
                foreach(var child in n.Children)Visit(child,depth+1);
            }
            else if(n.Kind=="rule"&&n.FieldGuid is Guid id&&id!=Guid.Empty&&n.Values!=null&&n.Operator!=null)fields.Add(id);
            else throw new ServiceExeption("شرط ناقص است.");
        }
        Visit(doc.Root,0);
        foreach(var f in doc.Filters)
        {
            if(f==null||f.Guid==Guid.Empty||!nodeIds.Add(f.Guid)||f.FieldGuid==Guid.Empty||string.IsNullOrWhiteSpace(f.Label)||f.Label.Length>128||
                f.Options==null||f.Options.Count>100||f.Options.Any(o=>o==null||string.IsNullOrWhiteSpace(o.Value)||o.Value.Length>256||string.IsNullOrWhiteSpace(o.Label)||o.Label.Length>128)||
                f.Options.Select(o=>o.Value).Distinct().Count()!=f.Options.Count)
                throw new ServiceExeption("تعریف فیلتر پویا معتبر نیست.");
            fields.Add(f.FieldGuid);
            if(f.LookupLabelFieldGuid is Guid labelId){if(labelId==Guid.Empty)throw new ServiceExeption("فیلد عنوان گزینه معتبر نیست.");fields.Add(labelId);}
        }
        return fields.Distinct().ToList();
    }
    private static string Parameter(object value,List<DapperParam> args)
    {
        if(args.Count>=1900)throw new ServiceExeption("تعداد پارامترهای گزارش بیش از حد مجاز است.");
        var name="runtimeFilter"+args.Count;args.Add(new(name,value));return "@"+name;
    }
    private static object Parse(string type,string value)
    {
        if(value==null||value.Length>256)throw new ServiceExeption("مقدار فیلتر معتبر نیست.");
        if(type=="text")return value;
        if(type=="number"&&decimal.TryParse(value,NumberStyles.AllowLeadingSign|NumberStyles.AllowDecimalPoint,CultureInfo.InvariantCulture,out var n))return n;
        if(type=="guid"&&Guid.TryParse(value,out var g))return g;
        if(type=="boolean"&&(value=="1"||value=="0"||bool.TryParse(value,out _)))return value=="1"||value.Equals("true",StringComparison.OrdinalIgnoreCase);
        if(type=="date"&&DateTime.TryParseExact(value,"yyyy-MM-dd",CultureInfo.InvariantCulture,DateTimeStyles.None,out var dt)&&dt.Year<9999)return dt;
        throw new ServiceExeption("نوع یا مقدار فیلتر معتبر نیست؛ تاریخ میلادی ISO و عدد انگلیسی وارد کنید.");
    }
    private static string LikeEscape(string value)=>value.Replace("~","~~").Replace("%","~%").Replace("_","~_").Replace("[","~[");
    public static string Predicate(FilterBinding field,string op,IReadOnlyList<string> values,List<DapperParam> args,bool legacy=false)
    {
        var sql=field.Sql;var type=Type(field.SqlType);
        if(values==null||values.Count>100||values.Any(v=>v==null||v.Length>256))throw new ServiceExeption("مقادیر شرط معتبر نیست.");
        if(op.StartsWith("legacy:",StringComparison.Ordinal))
        {
            if(!legacy||values.Count!=1||!int.TryParse(op[7..],out var code))throw new ServiceExeption("عملگر قدیمی نامعتبر است.");
            return ReportConditionSql.Build(sql,code,values[0],args);
        }
        if(op is "isNull" or "isNotNull")
        {
            if(values.Count!=0)throw new ServiceExeption("شرط NULL نباید مقدار داشته باشد.");
            return sql+(op=="isNull"?" IS NULL":" IS NOT NULL");
        }
        if(type=="other")throw new ServiceExeption("نوع ستون برای فیلتر قابل پشتیبانی نیست.");
        if(op is "contains" or "starts" or "ends")
        {
            if(type!="text"||values.Count!=1)throw new ServiceExeption("عملگر متنی معتبر نیست.");
            var v=LikeEscape(values[0]);v=op=="contains"?"%"+v+"%":op=="starts"?v+"%":"%"+v;
            return sql+" LIKE "+Parameter(v,args)+" ESCAPE '~'";
        }
        if(op=="in")
        {
            if(values.Count<1)throw new ServiceExeption("حداقل یک مقدار انتخاب کنید.");
            if(type=="date")throw new ServiceExeption("انتخاب چند تاریخ در این نسخه پشتیبانی نمی‌شود.");
            return sql+" IN ("+string.Join(",",values.Select(v=>Parameter(Parse(type,v),args)))+")";
        }
        if(op=="between")
        {
            if(values.Count!=2||type is not ("number" or "date"))throw new ServiceExeption("بازه به دو مقدار عددی یا تاریخ نیاز دارد.");
            var a=Parse(type,values[0]);var b=Parse(type,values[1]);
            if(((IComparable)a).CompareTo(b)>0)throw new ServiceExeption("ابتدای بازه نباید بعد از انتهای آن باشد.");
            return type=="date"?"("+sql+" >= "+Parameter(a,args)+" AND "+sql+" < "+Parameter(((DateTime)b).AddDays(1),args)+")":
                "("+sql+" >= "+Parameter(a,args)+" AND "+sql+" <= "+Parameter(b,args)+")";
        }
        if(values.Count!=1)throw new ServiceExeption("شرط به یک مقدار نیاز دارد.");
        if(op is not ("eq" or "ne" or "gt" or "gte" or "lt" or "lte"))throw new ServiceExeption("عملگر معتبر نیست.");
        if(op is not ("eq" or "ne")&&type is not ("number" or "date"))throw new ServiceExeption("مقایسه ترتیبی برای این نوع ستون معتبر نیست.");
        var parsed=Parse(type,values[0]);
        if(type=="date")
        {
            var day=(DateTime)parsed;
            return op switch{
                "eq"=>"("+sql+" >= "+Parameter(day,args)+" AND "+sql+" < "+Parameter(day.AddDays(1),args)+")",
                "ne"=>"("+sql+" < "+Parameter(day,args)+" OR "+sql+" >= "+Parameter(day.AddDays(1),args)+")",
                "gt"=>sql+" >= "+Parameter(day.AddDays(1),args),"lte"=>sql+" < "+Parameter(day.AddDays(1),args),
                "gte"=>sql+" >= "+Parameter(day,args),_=>sql+" < "+Parameter(day,args)};
        }
        return sql+" "+(op switch{"eq"=>"=","ne"=>"<>","gt"=>">","gte"=>">=","lt"=>"<",_=>"<="})+" "+Parameter(parsed,args);
    }
    public static void ValidateFilter(RuntimeFilter f,FilterBinding field)
    {
        var type=Type(field.SqlType);
        if(f.Control switch{
            "text"=>type!="text"||f.Operator is not ("eq" or "contains" or "starts" or "ends"),
            "number"=>type!="number"||f.Operator is not ("eq" or "gte" or "lte" or "gt" or "lt"),
            "date"=>type!="date"||f.Operator is not ("eq" or "gte" or "lte"),
            "range"=>type is not ("number" or "date")||f.Operator!="between",
            "select"=>type is not ("number" or "text" or "guid" or "boolean")||f.Operator!="eq"||(f.LookupLabelFieldGuid==null&&f.Options.Count==0),
            "multi"=>type is not ("number" or "text" or "guid" or "boolean")||f.Operator!="in"||(f.LookupLabelFieldGuid==null&&f.Options.Count==0),
            _=>true})throw new ServiceExeption("نوع کنترل یا عملگر فیلتر با نوع فیلد سازگار نیست.");
        if(f.Control is not ("select" or "multi")&&f.Options.Count!=0)throw new ServiceExeption("گزینه‌ها فقط برای فیلتر انتخابی مجاز هستند.");
        if(f.LookupLabelFieldGuid.HasValue&&(f.Control is not ("select" or "multi")||f.Options.Count!=0))throw new ServiceExeption("منبع گزینه پویا فقط برای فیلتر انتخابی بدون گزینه دستی مجاز است.");
        foreach(var o in f.Options)Parse(type,o.Value);
    }
    public static FilterBinding RuntimeBinding(RuntimeFilter f,IReadOnlyDictionary<Guid,FilterBinding> bindings,List<DapperParam> args)
    {
        if(!bindings.TryGetValue(f.FieldGuid,out var binding))throw new ServiceExeption("فیلد فیلتر خارج از دسترسی نقش جاری است.");
        return ReportExpressionSql.Apply(binding,f.Transformations,args);
    }
    public static string Compile(FilterDocument doc,IReadOnlyDictionary<Guid,FilterBinding> bindings,IReadOnlyList<RuntimeValue>? supplied,List<DapperParam> args)
    {
        var ids=FieldIds(doc);if(ids.Any(id=>!bindings.ContainsKey(id)))throw new ServiceExeption("فیلد شرط یا فیلتر خارج از دسترسی نقش جاری است.");
        string Group(FilterRule n)
        {
            if(n.Kind=="rule")
            {
                if(n.Transformations?.Count>0&&n.Operator!.StartsWith("legacy:",StringComparison.Ordinal))
                    throw new ServiceExeption("برای تبدیل مقدار، ابتدا عملگر شرط قدیمی را تغییر دهید.");
                var binding=ReportExpressionSql.Apply(bindings[n.FieldGuid!.Value],n.Transformations,args);
                return Predicate(binding,n.Operator!,n.Values!,args,true);
            }
            var parts=n.Children!.Select(Group).Where(x=>x.Length>0).ToList();
            return parts.Count==0?"":"("+string.Join(n.Logic=="and"?" AND ":" OR ",parts)+")";
        }
        var pieces=new List<string>();var fixedSql=Group(doc.Root);if(fixedSql.Length>0)pieces.Add(fixedSql);
        var runtime=supplied??Array.Empty<RuntimeValue>();
        if(runtime.Count>40||runtime.Any(r=>r==null||r.Values==null)||runtime.Select(r=>r.FilterGuid).Distinct().Count()!=runtime.Count||
            runtime.Any(r=>!doc.Filters.Any(f=>f.Guid==r.FilterGuid)))throw new ServiceExeption("شناسه فیلتر زمان اجرا معتبر نیست.");
        var map=runtime.ToDictionary(r=>r.FilterGuid);
        foreach(var f in doc.Filters)
        {
            var active=map.TryGetValue(f.Guid,out var value)&&value.Values.Count>0;
            // Validate even unused filters; only active ones contribute SQL parameters.
            var binding=RuntimeBinding(f,bindings,active?args:new List<DapperParam>());
            ValidateFilter(f,binding);
            if(f.LookupLabelFieldGuid is Guid labelId)
                ReportLookupSql.ValidateTypes(binding,labelId==f.FieldGuid?binding:bindings[labelId]);
            if(!active)continue;
            if(f.LookupLabelFieldGuid==null && (f.Control is "select" or "multi") && value!.Values.Any(v=>!f.Options.Any(o=>o.Value==v)))throw new ServiceExeption("مقدار انتخاب‌شده جزو گزینه‌های فیلتر نیست.");
            pieces.Add(Predicate(binding,f.Operator,value!.Values,args));
        }
        return string.Join(" AND ",pieces);
    }
}
