using Application.Common.Exceptions;
using System.Text.Json.Serialization;

namespace Application.Core.Report_core.Queries;

public sealed record FormulaCondition(Guid FieldGuid,string Operator,List<string> Values,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? Transformations=null);
public sealed record ReportFormula(string Kind,Guid? OtherFieldGuid,List<FormulaCondition>? Conditions,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? PrimaryTransformations=null,
    [property:JsonIgnore(Condition=JsonIgnoreCondition.WhenWritingNull)] List<FieldTransformation>? OtherTransformations=null);

public static class ReportFormulaSql
{
    private static readonly HashSet<string> Binary=new(){"add","subtract","multiply","divide","ratio","percentRatio"};
    private static readonly HashSet<string> Conditional=new(){"countWhere","sumWhere","percentWhere"};
    public static IEnumerable<Guid> Dependencies(OutputColumnDefinition c)
    {
        yield return c.ReportFieldGuid;
        if(c.Formula?.OtherFieldGuid is Guid other)yield return other;
        foreach(var condition in c.Formula?.Conditions??new())
        {
            if(condition==null)throw new ServiceExeption("شرط محاسبه ناقص است.");
            yield return condition.FieldGuid;
        }
    }
    public static void Validate(OutputColumnDefinition c)
    {
        if(c.Mode!="formula")
        {
            if(c.Formula!=null)throw new ServiceExeption("فرمول فقط برای محاسبه پیشرفته مجاز است.");
            return;
        }
        var f=c.Formula??throw new ServiceExeption("محاسبه پیشرفته تعریف نشده است.");
        if(c.CaseDefinition!=null||f.Kind==null||!Binary.Contains(f.Kind)&&!Conditional.Contains(f.Kind))
            throw new ServiceExeption("نوع محاسبه پیشرفته معتبر نیست.");
        if(Binary.Contains(f.Kind))
        {
            if(f.OtherFieldGuid==null||f.OtherFieldGuid==Guid.Empty||f.Conditions?.Count>0)
                throw new ServiceExeption("فیلد دوم محاسبه الزامی است.");
        }
        else if(f.OtherFieldGuid!=null||f.OtherTransformations?.Count>0||f.Conditions==null||f.Conditions.Count<1||f.Conditions.Count>20||
                f.Conditions.Any(x=>x==null||x.FieldGuid==Guid.Empty||x.Operator==null||x.Operator.StartsWith("legacy:")||x.Values==null))
            throw new ServiceExeption("یک تا ۲۰ شرط معتبر برای محاسبه لازم است.");
    }
    public static OutputSqlColumn Build(OutputColumnDefinition definition,string alias,string defaultLabel,Func<Guid,FilterBinding> bind,List<DapperParam> args)
    {
        Validate(definition);
        var f=definition.Formula!;
        var primary=ReportExpressionSql.Apply(bind(definition.ReportFieldGuid),f.PrimaryTransformations,args);
        static string Number(FilterBinding b)
        {
            if(ReportFilterSql.Type(b.SqlType)!="number")throw new ServiceExeption("فیلد محاسبه باید عددی باشد.");
            return "CAST("+b.Sql+" AS decimal(28,6))";
        }
        string expression;bool aggregate;
        if(Binary.Contains(f.Kind))
        {
            var a=Number(primary);var b=Number(ReportExpressionSql.Apply(bind(f.OtherFieldGuid!.Value),f.OtherTransformations,args));
            aggregate=f.Kind is "ratio" or "percentRatio";
            if(aggregate){a="CAST(SUM("+a+") AS decimal(28,6))";b="CAST(SUM("+b+") AS decimal(28,6))";}
            expression=f.Kind switch{
                "add"=>a+" + "+b,"subtract"=>a+" - "+b,"multiply"=>a+" * "+b,
                _=>a+" / NULLIF("+b+",0)"};
            if(f.Kind=="percentRatio")expression="("+expression+") * 100";
        }
        else
        {
            aggregate=true;
            var predicate=string.Join(" AND ",f.Conditions!.Select(c=>ReportFilterSql.Predicate(ReportExpressionSql.Apply(bind(c.FieldGuid),c.Transformations,args),c.Operator,c.Values,args)));
            // Count an actual non-null base value, not an unmatched outer-join placeholder.
            var count="COUNT_BIG(CASE WHEN ("+predicate+") THEN "+primary.Sql+" END)";
            if(f.Kind=="countWhere")expression=count;
            else if(f.Kind=="sumWhere")expression="SUM(CASE WHEN ("+predicate+") THEN "+Number(primary)+" ELSE CAST(0 AS decimal(28,6)) END)";
            else expression="CAST("+count+" AS decimal(28,6)) / NULLIF(CAST(COUNT_BIG("+primary.Sql+") AS decimal(28,6)),0) * 100";
        }
        return new(alias,string.IsNullOrWhiteSpace(definition.Label)?defaultLabel:definition.Label.Trim(),
            "("+expression+")",aggregate,false,true,true,106,true);
    }
}
