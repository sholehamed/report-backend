using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public sealed class ReportLayoutExpressionTextTests
{
    private static LayoutExpression Ref(Guid id)=>new("reference",ReferenceGuid:id);
    private static LayoutExpression Text(string? value)=>new("literal",LiteralType:"text",Literal:value);
    private static LayoutExpression Num(string? value)=>new("literal",LiteralType:"number",Literal:value);
    private static LayoutExpression Op(string kind,LayoutExpression a,LayoutExpression? b=null,LayoutExpression? c=null)
        =>new(kind,Left:a,Right:b,Else:c);
    private static LayoutExpressionDefinition Cell(Guid id,string type,LayoutExpression expression)=>new(id,"محاسبه",type,expression);
    private static LayoutExpressionValue Eval(string type,LayoutExpression expression)
        =>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),new[]{Cell(Guid.NewGuid(),type,expression)})
            .Evaluate(new Dictionary<Guid,string?>()).Single();

    [Fact]
    public void CombinesPersianAndEnglishFieldsParametersAndCalculatedValues()
    {
        var name=Guid.NewGuid();var project=Guid.NewGuid();var count=Guid.NewGuid();var total=Guid.NewGuid();var summary=Guid.NewGuid();
        var symbols=new[]{new LayoutExpressionSymbol(name,"field","text"),new LayoutExpressionSymbol(project,"parameter","text"),
            new LayoutExpressionSymbol(count,"aggregate","number")};
        var plan=ReportLayoutExpressionContract.Compile(symbols,new[]{
            Cell(summary,"text",Op("concat",Op("concat",Op("concat",Op("concat",Op("trim",Ref(name)),Text(" - ")),Ref(project)),
                Text(" : ")),Op("toText",Ref(total)))),
            Cell(total,"number",Op("add",Ref(count),Num("5")))});
        var result=plan.Evaluate(new Dictionary<Guid,string?>{{name,"  علی احمدی "},{project,"Project A"},{count,"245"}}).ToDictionary(v=>v.CellGuid);
        Assert.Equal("250",result[total].Value);
        Assert.Equal("علی احمدی - Project A : 250",result[summary].Value);
    }

    [Fact]
    public void CaseTrimReplaceContainsAndEmptyStringsHaveStableSemantics()
    {
        Assert.Equal("AB فارسی",Eval("text",Op("upper",Text("ab فارسی"))).Value);
        Assert.Equal("ab فارسی",Eval("text",Op("lower",Text("AB فارسی"))).Value);
        Assert.Equal("a  b",Eval("text",Op("trim",Text("  a  b \t"))).Value);
        Assert.Equal("گزارش جدید جدید",Eval("text",Op("replace",Text("گزارش قدیم قدیم"),Text("قدیم"),Text("جدید"))).Value);
        Assert.Equal("aa",Eval("text",Op("replace",Text("a-a"),Text("-"),Text(""))).Value);
        Assert.Equal("true",Eval("boolean",Op("contains",Text("گزارش تهران"),Text("تهران"))).Value);
        Assert.Equal("false",Eval("boolean",Op("contains",Text("ABC"),Text("abc"))).Value);
        Assert.Equal("true",Eval("boolean",Op("contains",Text(""),Text(""))).Value);
        Assert.Equal("",Eval("text",Op("concat",Text(""),Text(""))).Value);
        Assert.Null(Eval("text",Op("concat",Text("x"),Text(null))).Value);
        Assert.Equal("x",Eval("text",Op("concat",Text("x"),Op("coalesce",Text(null),Text("")))).Value);
        Assert.Null(Eval("boolean",Op("contains",Text(null),Text(""))).Value);
        Assert.Null(Eval("text",Op("replace",Text("a"),Text(null),Text("b"))).Value);
        Assert.Null(Eval("text",Op("toText",Num(null))).Value);
        Assert.Equal("true",Eval("text",Op("toText",new("literal",LiteralType:"boolean",Literal:"true"))).Value);
    }

    [Fact]
    public void SubstringAndLengthUseUnicodeScalarsWithoutSplittingSurrogates()
    {
        Assert.Equal("4",Eval("number",Op("length",Text("A😀بZ"))).Value);
        Assert.Equal("😀ب",Eval("text",Op("substring",Text("A😀بZ"),Num("1"),Num("2"))).Value);
        Assert.Equal("",Eval("text",Op("substring",Text("😀"),Num("1"),Num("0"))).Value);
        Assert.Equal("0",Eval("number",Op("length",Text(""))).Value);
        Assert.Null(Eval("number",Op("length",Text(null))).Value);
        Assert.Null(Eval("text",Op("substring",Text("abc"),Num(null),Num("1"))).Value);
        Assert.Throws<ServiceExeption>(()=>Eval("text",Text("\ud800")));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("substring",Text("😀"),Num("1"),Num("1"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("substring",Text("abc"),Num("-1"),Num("1"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("substring",Text("abc"),Num("0.5"),Num("1"))));
    }

    [Fact]
    public void FormatsExactFractionsWithoutCultureOrIntermediateRounding()
    {
        Assert.Equal("12.30",Eval("text",Op("formatNumber",Num("12.3"),Num("2"))).Value);
        Assert.Equal("-1.24",Eval("text",Op("formatNumber",Num("-1.235"),Num("2"))).Value);
        Assert.Equal("33.33%",Eval("text",Op("formatPercent",Op("divide",Num("1"),Num("3")),Num("2"))).Value);
        Assert.Equal("0.333333",Eval("text",Op("toText",Op("divide",Num("1"),Num("3")))).Value);
        Assert.Equal("7",Eval("text",Op("formatNumber",Num("7.49"),Num("0"))).Value);
        Assert.Null(Eval("text",Op("formatPercent",Num(null),Num("2"))).Value);
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("formatNumber",Num("1"),Num("7"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("formatPercent",Num("1"),Num("0.5"))));
    }

    [Fact]
    public void RejectsWrongTypesArityAndUnboundedTextExpansion()
    {
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("concat",Text("x"),Num("1"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("upper",Text("x"),Text("y"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("replace",Text("x"),Text("x"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("substring",Text("x"),Text("0"),Num("1"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("replace",Text("x"),Text(""),Text("y"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("formatNumber",Text("1"),Num("2"))));
        var max=new string('x',ReportLayoutExpressionContract.MaxTextLength);
        Assert.Equal(max,Eval("text",Op("concat",Text(max),Text(""))).Value);
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("concat",Text(max),Text("x"))));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("replace",Text(max),Text("x"),Text(max))));
    }

    [Fact]
    public void TextDependenciesStillRejectCyclesAndUnknownReferences()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),
            new[]{Cell(a,"text",Op("concat",Ref(b),Text("!"))),Cell(b,"text",Op("upper",Ref(a)))}));
        Assert.Throws<ServiceExeption>(()=>Eval("text",Op("replace",Text("x"),Text("x"),Ref(a))));
    }
}
