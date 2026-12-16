using System.Globalization;
using System.Numerics;
using Application.Common.Exceptions;
using static Application.Core.Report_core.Queries.ReportTableFooterContract;

namespace Application.Core.Report_core.Queries;

public sealed record ReportPivotFormula(string Kind,Guid? MeasureGuid=null,string? Constant=null,
    ReportPivotFormula? Left=null,ReportPivotFormula? Right=null);

internal static class ReportPivotFormulaContract
{
    private static ServiceExeption Denied()=>new("فرمول محاسباتی جدول متقاطع معتبر نیست.");

    internal static ReportPivotFormula Freeze(ReportPivotFormula? formula,IReadOnlySet<Guid> baseMeasures)
    {
        var count=0;
        ReportPivotFormula Visit(ReportPivotFormula? node,int depth)
        {
            if(node==null||depth>8||++count>32)throw Denied();
            switch(node.Kind)
            {
                case "measure":
                    if(!node.MeasureGuid.HasValue||!baseMeasures.Contains(node.MeasureGuid.Value)||
                        node.Constant!=null||node.Left!=null||node.Right!=null)throw Denied();
                    return node;
                case "constant":
                    if(node.MeasureGuid.HasValue||node.Left!=null||node.Right!=null||node.Constant==null)throw Denied();
                    _=Parse(node.Constant);
                    return node;
                case "add":case "subtract":case "multiply":case "divide":
                    if(node.MeasureGuid.HasValue||node.Constant!=null)throw Denied();
                    return node with{Left=Visit(node.Left,depth+1),Right=Visit(node.Right,depth+1)};
                default:throw Denied();
            }
        }
        return Visit(formula,1);
    }

    private readonly record struct Fraction(BigInteger N,BigInteger D)
    {
        internal static Fraction Make(BigInteger n,BigInteger d)
        {
            if(d.IsZero)throw Denied();
            if(d.Sign<0){n=-n;d=-d;}
            var gcd=BigInteger.GreatestCommonDivisor(BigInteger.Abs(n),d);
            n/=gcd;d/=gcd;
            if(n.GetBitLength()>4096||d.GetBitLength()>4096)throw Denied();
            return new(n,d);
        }
    }

    private static Fraction Parse(string text)
    {
        if(text.Length is <1 or >30)throw Denied();
        var negative=text[0]=='-';
        var unsigned=negative?text[1..]:text;
        var dot=unsigned.IndexOf('.');
        var whole=dot<0?unsigned:unsigned[..dot];
        var fraction=dot<0?"":unsigned[(dot+1)..];
        if(whole.Length==0||whole.Length+fraction.Length>28||fraction.Length>8||
            (dot>=0&&fraction.Length==0)||whole.Any(c=>c is <'0' or >'9')||
            fraction.Any(c=>c is <'0' or >'9'))throw Denied();
        var n=BigInteger.Parse(whole+fraction,CultureInfo.InvariantCulture);
        return Fraction.Make(negative?-n:n,Pow10(fraction.Length));
    }

    internal static string? Evaluate(ReportPivotFormula formula,
        Func<Guid,(BigInteger Numerator,BigInteger Denominator)?> resolve)
    {
        Fraction? Visit(ReportPivotFormula node)
        {
            if(node.Kind=="constant")return Parse(node.Constant!);
            if(node.Kind=="measure")
            {
                var value=resolve(node.MeasureGuid!.Value);
                return value.HasValue?Fraction.Make(value.Value.Numerator,value.Value.Denominator):null;
            }
            var left=Visit(node.Left!);var right=Visit(node.Right!);
            if(!left.HasValue||!right.HasValue)return null;
            var a=left.Value;var b=right.Value;
            return node.Kind switch
            {
                "add"=>Fraction.Make(a.N*b.D+b.N*a.D,a.D*b.D),
                "subtract"=>Fraction.Make(a.N*b.D-b.N*a.D,a.D*b.D),
                "multiply"=>Fraction.Make(a.N*b.N,a.D*b.D),
                "divide"=>b.N.IsZero?null:Fraction.Make(a.N*b.D,a.D*b.N),
                _=>throw Denied()
            };
        }
        var result=Visit(formula);
        if(!result.HasValue)return null;
        var formatted=Format(RoundRatio(result.Value.N*Pow10(6),result.Value.D),6);
        if(formatted.Length>128)throw Denied();
        return formatted;
    }
}
