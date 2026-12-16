using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public sealed class ReportLayoutExpressionTests
{
    private static LayoutExpression Ref(Guid id)=>new("reference",ReferenceGuid:id);
    private static LayoutExpression Lit(string type,string? value)=>new("literal",LiteralType:type,Literal:value);
    private static LayoutExpression Num(string? value)=>Lit("number",value);
    private static LayoutExpression Op(string kind,LayoutExpression a,LayoutExpression b)=>new(kind,Left:a,Right:b);
    private static LayoutExpressionDefinition Cell(Guid id,string type,LayoutExpression expression)=>new(id,"محاسبه",type,expression);
    private static LayoutExpressionSymbol Symbol(Guid id,string source="aggregate",string type="number")=>new(id,source,type);
    private static IReadOnlyDictionary<Guid,string?> NoValues=>new Dictionary<Guid,string?>();

    [Fact]
    public void WeightedPercentUsesAggregateNumeratorAndDenominatorAndExactDependencies()
    {
        var failed=Guid.NewGuid();var total=Guid.NewGuid();var ratio=Guid.NewGuid();var percent=Guid.NewGuid();
        var recovered=Guid.NewGuid();
        var plan=ReportLayoutExpressionContract.Compile(new[]{Symbol(failed),Symbol(total)},new[]{
            Cell(percent,"number",Op("multiply",Ref(ratio),Num("100"))),
            Cell(recovered,"number",Op("multiply",Ref(ratio),Ref(total))),
            Cell(ratio,"number",Op("divide",Ref(failed),Ref(total)))});
        Assert.Equal(ratio,plan.Definitions[0].CellGuid);
        var values=plan.Evaluate(new Dictionary<Guid,string?>{{failed,"1"},{total,"3"}}).ToDictionary(v=>v.CellGuid);
        Assert.Equal("0.333333",values[ratio].Value);
        Assert.Equal("33.333333",values[percent].Value);
        Assert.Equal("1",values[recovered].Value); // no intermediate rounding
        values=plan.Evaluate(new Dictionary<Guid,string?>{{failed,"0"},{total,"0"}}).ToDictionary(v=>v.CellGuid);
        Assert.Null(values[ratio].Value);Assert.Null(values[percent].Value);
    }

    [Fact]
    public void CombinesAuthorizedFieldsParametersAndCellsWithTypedConditions()
    {
        var field=Guid.NewGuid();var parameter=Guid.NewGuid();var cell=Guid.NewGuid();
        var condition=Guid.NewGuid();var label=Guid.NewGuid();var result=Guid.NewGuid();
        var symbols=new[]{Symbol(field,"field"),Symbol(parameter,"parameter"),Symbol(cell,"cell","text")};
        var plan=ReportLayoutExpressionContract.Compile(symbols,new[]{
            Cell(condition,"boolean",Op("gt",Ref(field),Ref(parameter))),
            Cell(label,"text",new("if",Left:Ref(condition),Right:Ref(cell),Else:Lit("text","مجاز"))),
            Cell(result,"text",Op("coalesce",Ref(label),Lit("text","نامشخص")))});
        var inputs=new Dictionary<Guid,string?>{{field,"12.34"},{parameter,"10"},{cell,"خارج از مشخصات"}};
        Assert.Equal(new[]{"true","خارج از مشخصات","خارج از مشخصات"},plan.Evaluate(inputs).Select(v=>v.Value).ToArray());
        inputs[field]="10";Assert.Equal("مجاز",plan.Evaluate(inputs).Last().Value);
        inputs[field]=null;Assert.Equal("نامشخص",plan.Evaluate(inputs).Last().Value);
        inputs[field]="12.34";inputs[cell]="";Assert.Equal("",plan.Evaluate(inputs).Last().Value);
    }

    [Fact]
    public void RejectsSelfIndirectCyclesUnknownAndConflictingIdsBeforeValues()
    {
        var a=Guid.NewGuid();var b=Guid.NewGuid();var c=Guid.NewGuid();
        void Invalid(params LayoutExpressionDefinition[] definitions)=>
            Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),definitions));
        Invalid(Cell(a,"number",Ref(a)));
        Invalid(Cell(a,"number",Ref(b)),Cell(b,"number",Ref(c)),Cell(c,"number",Ref(a)));
        Invalid(Cell(a,"number",Ref(Guid.NewGuid())));
        Invalid(Cell(a,"number",Num("1")),Cell(a,"number",Num("2")));
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionContract.Compile(new[]{Symbol(a)},new[]{Cell(a,"number",Num("1"))}));
    }

    [Fact]
    public void RejectsWrongTypesUnknownOperationsAndAmbiguousPayloads()
    {
        var id=Guid.NewGuid();
        void Invalid(string type,LayoutExpression expression)=>Assert.Throws<ServiceExeption>(()=>
            ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),new[]{Cell(id,type,expression)}));
        Invalid("number",Op("add",Num("1"),Lit("text","2")));
        Invalid("number",Op("eval",Num("1"),Num("2")));
        Invalid("text",Num("1"));
        Invalid("number",new("if",Left:Num("1"),Right:Num("2"),Else:Num("3")));
        Invalid("text",new("if",Left:Lit("boolean","true"),Right:Lit("text","x"),Else:Num("1")));
        Invalid("number",Num("1e3"));
        Invalid("boolean",Lit("boolean","True"));
        Invalid("number",Num("1") with{Right=Num("2")});
        Invalid("number",Num("1") with{ReferenceGuid=id});
        Invalid("number",Op("add",Num("1"),Num("2")) with{Else=Num("3")});
    }

    [Fact]
    public void NumericPrecisionAndNullsAreDeterministic()
    {
        var definitions=new[]{
            Cell(Guid.NewGuid(),"number",Op("subtract",Num("99999999999999999999999999999999999999"),Num("99999999999999999999999999999999999998"))),
            Cell(Guid.NewGuid(),"number",Op("divide",Num("-1"),Num("2000000"))),
            Cell(Guid.NewGuid(),"number",Op("divide",Num("1"),Num("0"))),
            Cell(Guid.NewGuid(),"boolean",Op("equal",Num("1.00"),Num("1"))),
            Cell(Guid.NewGuid(),"boolean",Op("equal",Lit("text",""),Lit("text",null))),
            Cell(Guid.NewGuid(),"boolean",Op("and",Lit("boolean","false"),Lit("boolean",null))),
            Cell(Guid.NewGuid(),"number",new("if",Left:Lit("boolean","false"),Right:Op("divide",Num("1"),Num("0")),Else:Num("2")))};
        var plan=ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),definitions);
        Assert.Equal(new string?[]{"1","-0.000001",null,"true",null,null,"2"},plan.Evaluate(NoValues).Select(v=>v.Value).ToArray());
    }

    [Fact]
    public void EnforcesInputShapeGraphBoundsAndCancellation()
    {
        var input=Guid.NewGuid();var id=Guid.NewGuid();
        var plan=ReportLayoutExpressionContract.Compile(new[]{Symbol(input)},new[]{Cell(id,"number",Ref(input))});
        Assert.Throws<ServiceExeption>(()=>plan.Evaluate(NoValues));
        Assert.Throws<ServiceExeption>(()=>plan.Evaluate(new Dictionary<Guid,string?>{{input,"bad"}}));
        Assert.Throws<ServiceExeption>(()=>plan.Evaluate(new Dictionary<Guid,string?>{{input,"1"},{Guid.NewGuid(),"2"}}));
        LayoutExpression deep=Num("1");
        for(var i=0;i<ReportLayoutExpressionContract.MaxDepth;i++)deep=Op("add",deep,Num("1"));
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),new[]{Cell(id,"number",deep)}));
        LayoutExpression large=Num("1");
        for(var i=0;i<9;i++)large=Op("add",large,large);
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),new[]{Cell(id,"number",large)}));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>plan.Evaluate(new Dictionary<Guid,string?>{{input,"1"}},cts.Token));
        Assert.ThrowsAny<OperationCanceledException>(()=>ReportLayoutExpressionContract.Compile(Array.Empty<LayoutExpressionSymbol>(),new[]{Cell(id,"number",Num("1"))},cts.Token));
    }
}
