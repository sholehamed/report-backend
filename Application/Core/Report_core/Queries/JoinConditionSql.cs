using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Sides are relative to the stored relation (src/dest), or to its oriented join snapshot.
public sealed record JoinCondition(string Side,string Column,string Operator,string Kind,string? OtherSide,string? OtherColumn,List<string>? Values,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? OtherTransformations=null);
public static class JoinConditionSql
{
    private static readonly JsonSerializerOptions Options=new(JsonSerializerDefaults.Web);
    public static List<JoinCondition> Read(string? json)
    {
        if(string.IsNullOrWhiteSpace(json))return new();
        try{return JsonSerializer.Deserialize<List<JoinCondition>>(json,Options)??throw new ServiceExeption("شروط رابطه معتبر نیست.");}
        catch(JsonException){throw new ServiceExeption("شروط رابطه معتبر نیست.");}
    }
    public static string? Write(IReadOnlyList<JoinCondition>? conditions)=>conditions==null||conditions.Count==0?null:JsonSerializer.Serialize(conditions,Options);
    public static string? Reverse(string? json)
    {
        static string Flip(string side)=>side switch{"src"=>"dest","dest"=>"src",_=>throw new ServiceExeption("طرف شرط رابطه معتبر نیست.")};
        return Write(Read(json).Select(c=>c with{Side=Flip(c.Side),OtherSide=c.OtherSide==null?null:Flip(c.OtherSide)}).ToList());
    }
    public static bool Compatible(int left,int right)
    {
        var a=ReportFilterSql.Type(left);var b=ReportFilterSql.Type(right);
        return a==b&&a!="other" || left==right&&left is 41 or 43 or 165 or 173;
    }
    public static IReadOnlyList<string> Compile(string? json,SqlSourceInfo src,SqlSourceInfo dest,string srcAlias,string destAlias,List<DapperParam> parameters)
    {
        var conditions=Read(json);
        if(conditions.Count>40)throw new ServiceExeption("حداکثر ۴۰ شرط تکمیلی برای هر رابطه مجاز است.");
        FilterBinding Bind(string side,string column)
        {
            var (source,alias)=side switch{"src"=>(src,srcAlias),"dest"=>(dest,destAlias),_=>throw new ServiceExeption("طرف شرط رابطه معتبر نیست.")};
            var field=source.Columns.FirstOrDefault(c=>c.ColumnName==column)??throw new ServiceExeption("ستون شرط رابطه در منبع SQL وجود ندارد.");
            return new(SqlSourceMetadata.Quote(alias)+"."+SqlSourceMetadata.Quote(field.ColumnName),field.SystemTypeId);
        }
        var result=new List<string>();
        foreach(var condition in conditions)
        {
            if(condition==null||string.IsNullOrWhiteSpace(condition.Column)||string.IsNullOrWhiteSpace(condition.Operator))
                throw new ServiceExeption("شرط رابطه ناقص است.");
            var left=ReportExpressionSql.Apply(Bind(condition.Side,condition.Column),condition.Transformations,parameters);
            if(condition.Kind=="column")
            {
                if(condition.OtherSide==null||condition.OtherColumn==null||condition.OtherSide==condition.Side||condition.Values?.Count>0||
                    condition.Operator is not ("eq" or "ne" or "gt" or "gte" or "lt" or "lte"))
                    throw new ServiceExeption("مقایسه ستون‌های رابطه معتبر نیست.");
                var right=ReportExpressionSql.Apply(Bind(condition.OtherSide,condition.OtherColumn),condition.OtherTransformations,parameters);
                if(!Compatible(left.SqlType,right.SqlType)||condition.Operator is not ("eq" or "ne")&&ReportFilterSql.Type(left.SqlType) is not ("number" or "date"))
                    throw new ServiceExeption("نوع ستون‌های شرط رابطه سازگار نیست.");
                var op=condition.Operator switch{"eq"=>"=","ne"=>"<>","gt"=>">","gte"=>">=","lt"=>"<",_=>"<="};
                result.Add(left.Sql+" "+op+" "+right.Sql);
            }
            else if(condition.Kind=="value")
            {
                if(condition.OtherSide!=null||condition.OtherColumn!=null||condition.OtherTransformations?.Count>0||condition.Values==null||condition.Operator.StartsWith("legacy:"))
                    throw new ServiceExeption("مقدار شرط رابطه معتبر نیست.");
                result.Add(ReportFilterSql.Predicate(left,condition.Operator,condition.Values,parameters));
            }
            else throw new ServiceExeption("نوع شرط رابطه معتبر نیست.");
        }
        return result;
    }
    // Display only; values are never used as SQL by this method.
    public static string Describe(string? json,string src,string dest)
    {
        string Name(string side)=>side=="src"?src:dest;
        return string.Join(" AND ",Read(json).Select(c=>Name(c.Side)+"."+c.Column+" "+c.Operator+" "+
            (c.Kind=="column"?Name(c.OtherSide??"")+"."+c.OtherColumn:string.Join(", ",c.Values??new()))));
    }
}
