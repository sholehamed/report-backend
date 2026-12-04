using System.Globalization;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// This document contains data only: function identifiers and named arguments, never SQL.
public sealed record FieldTransformation(string Function,Dictionary<string,string> Arguments);
public sealed record FieldExpression(Guid FieldGuid,List<FieldTransformation>? Transformations);

public static class ReportExpressionSql
{
    public const int MaxSteps=8;
    public const int MaxPosition=4000;
    public const int MaxValueLength=256;

    // Bindings must come from the server's authorized report-field resolver.
    public static FilterBinding Compile(FieldExpression expression,IReadOnlyDictionary<Guid,FilterBinding> authorized,
        List<DapperParam> parameters)
    {
        if(expression==null||expression.FieldGuid==Guid.Empty||!authorized.TryGetValue(expression.FieldGuid,out var binding))
            throw new ServiceExeption("فیلد عبارت خارج از دسترسی یا متعلق به گزارش نیست.");
        return Apply(binding,expression.Transformations,parameters);
    }

    // Only server-built, quoted bindings may be passed here; never accept a binding from a request.
    // Compile once and reuse the exact result in SELECT/GROUP BY (including parameter names).
    public static FilterBinding Apply(FilterBinding input,IReadOnlyList<FieldTransformation>? steps,List<DapperParam> parameters)
    {
        if(steps==null||steps.Count==0)return input;
        if(steps.Count>MaxSteps)throw new ServiceExeption("حداکثر ۸ تبدیل برای هر فیلد مجاز است.");
        // Do not leak partially compiled parameters when a later step fails.
        var pending=new List<DapperParam>();
        string Parameter(object value)
        {
            if(parameters.Count+pending.Count>=1800)throw new ServiceExeption("تعداد پارامترهای گزارش بیش از حد مجاز است.");
            var name="reportExpr"+(parameters.Count+pending.Count);
            if(parameters.Any(p=>string.Equals(p.Name.TrimStart('@'),name,StringComparison.OrdinalIgnoreCase)))
                throw new ServiceExeption("نام پارامتر عبارت تکراری است.");
            pending.Add(new(name,value));
            return "@"+name;
        }

        var current=input;
        foreach(var step in steps)
        {
            if(step==null||step.Function==null||step.Arguments==null||step.Arguments.Count>2)
                throw Invalid();
            var arguments=step.Arguments;
            void Keys(params string[] names)
            {
                if(arguments.Count!=names.Length||names.Any(n=>!arguments.Keys.Contains(n,StringComparer.Ordinal))||
                    arguments.Values.Any(v=>v==null||v.Length>MaxValueLength))throw Invalid();
            }
            int Positive(string name)
            {
                if(!int.TryParse(arguments[name],NumberStyles.None,CultureInfo.InvariantCulture,out var number)||
                    number<1||number>MaxPosition)throw Invalid();
                return number;
            }
            var type=ReportFilterSql.Type(current.SqlType);
            var sql=current.Sql;
            var textType=current.SqlType is 231 or 239?231:167;
            void Text(){if(type!="text")throw new ServiceExeption("این تبدیل فقط روی فیلد متنی مجاز است.");}
            void Date(){if(type!="date")throw new ServiceExeption("این تبدیل فقط روی فیلد تاریخ واقعی مجاز است.");}
            void Convertible(){if(type is not ("text" or "number"))throw new ServiceExeption("تبدیل به عدد برای این نوع فیلد مجاز نیست.");}
            string NumericOperand()=>type=="text"?"NULLIF(LTRIM(RTRIM("+sql+")), N'')":sql;
            // Explicit Unicode MAX for text operations that otherwise risk truncation or
            // conversion to a shorter first operand. Ordinary extraction keeps varchar/nvarchar.
            string Unicode()=> "CONVERT(nvarchar(max), "+sql+")";

            current=step.Function switch
            {
                "left"=>Slice("LEFT"),
                "right"=>Slice("RIGHT"),
                "substring"=>Substring(),
                "trim"=>UnaryText("LTRIM(RTRIM(", "))"),
                "upper"=>UnaryText("UPPER(", ")"),
                "lower"=>UnaryText("LOWER(", ")"),
                "length"=>Length(),
                "replace"=>Replace(),
                "coalesce"=>NullText("COALESCE"),
                "nullIf"=>NullText("NULLIF"),
                "toInteger"=>ToNumber("int",56),
                "toDecimal"=>ToNumber("decimal(28,6)",106),
                "year"=>DatePart("YEAR"),
                "month"=>DatePart("MONTH"),
                "day"=>DatePart("DAY"),
                _=>throw Invalid()
            };

            FilterBinding Slice(string keyword)
            {
                Text();Keys("length");
                return new(keyword+"("+sql+", "+Parameter(Positive("length"))+")",textType);
            }
            FilterBinding Substring()
            {
                Text();Keys("start","length");
                var start=Positive("start");var length=Positive("length");
                return new("SUBSTRING("+sql+", "+Parameter(start)+", "+Parameter(length)+")",textType);
            }
            FilterBinding UnaryText(string prefix,string suffix)
            {
                Text();Keys();return new(prefix+sql+suffix,textType);
            }
            FilterBinding Length()
            {
                Text();Keys();return new("CONVERT(bigint, LEN("+sql+"))",127);
            }
            FilterBinding Replace()
            {
                Text();Keys("search","replacement");
                if(arguments["search"].Length==0||arguments["search"].Contains('\0')||arguments["replacement"].Contains('\0'))throw Invalid();
                return new("REPLACE("+Unicode()+", "+Parameter(arguments["search"])+", "+Parameter(arguments["replacement"])+")",231);
            }
            FilterBinding NullText(string keyword)
            {
                Text();Keys("value");
                return new(keyword+"("+Unicode()+", "+Parameter(arguments["value"])+")",231);
            }
            FilterBinding ToNumber(string target,int resultType)
            {
                Convertible();Keys();
                return new("TRY_CONVERT("+target+", "+NumericOperand()+")",resultType);
            }
            FilterBinding DatePart(string keyword)
            {
                Date();Keys();return new(keyword+"("+sql+")",56);
            }
        }
        parameters.AddRange(pending);
        return current;
    }

    private static ServiceExeption Invalid()=>new("تابع یا پارامترهای تبدیل مقدار معتبر نیست.");
}
