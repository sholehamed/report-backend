using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public class ReportPivotFormulaTests
{
    private static ReportPivotFormula Ref(ReportPivotMeasure m)=>new("measure",MeasureGuid:m.MeasureGuid);
    private static ReportPivotFormula Num(string n)=>new("constant",Constant:n);
    private static ReportPivotFormula Op(string kind,ReportPivotFormula l,ReportPivotFormula r)=>new(kind,Left:l,Right:r);
    private static ReportPivotMeasure Calc(string label,ReportPivotFormula f)=>new(Guid.NewGuid(),label,"formula",Formula:f);

    private static (IndependentDatasetSchema Schema,ReportAdvancedPivotDefinition Definition) Setup()
    {
        var fields=new[]{
            new CustomQueryVerifiedColumn(1,"پروژه",231,"nvarchar",40,0,0,true),
            new CustomQueryVerifiedColumn(2,"نوع",231,"nvarchar",40,0,0,true),
            new CustomQueryVerifiedColumn(3,"ناموفق",106,"decimal",13,28,8,true),
            new CustomQueryVerifiedColumn(4,"کل",106,"decimal",13,28,8,true)};
        var schema=new IndependentDatasetSchema(Guid.NewGuid(),fields);
        var f=fields.Select(TableLayoutField.From).ToArray();
        return (schema,new(2,schema.DatasetGuid,new[]{f[0]},new[]{f[1]},new[]{
            new ReportPivotMeasure(Guid.NewGuid(),"ناموفق","sum",f[2]),
            new ReportPivotMeasure(Guid.NewGuid(),"کل","sum",f[3]),
            new ReportPivotMeasure(Guid.NewGuid(),"میانگین","avg",f[2]),
            new ReportPivotMeasure(Guid.NewGuid(),"تعداد","count",f[2])}));
    }

    [Fact]
    public void WeightedPercentAndArithmeticRecomputeForEveryScope()
    {
        var (schema,def)=Setup();
        var a=def.Measures[0];var b=def.Measures[1];
        var percent=Calc("درصد",Op("divide",Op("multiply",Ref(a),Num("100")),Ref(b)));
        var difference=Calc("موفق",Op("subtract",Ref(b),Ref(a)));
        var combined=Calc("ترکیب",Op("add",Ref(a),Ref(b)));
        def=def with{Measures=new[]{percent,a,b,difference,combined}};
        var result=ReportAdvancedPivotContract.Evaluate(schema,def,new[]{
            new[]{"A","X","15","200"},new[]{"B","X","30","150"},
            new[]{"B","Y","0","0"}});
        Assert.Equal(new[]{"7.5","15","200","185","215"},result.Rows[0].Totals);
        Assert.Equal(new[]{"20","30","150","120","180"},result.Rows[1].Totals);
        Assert.Equal(new string?[]{null,"0","0","0","0"},result.Rows[1].Cells[1]);
        Assert.Equal(new string?[]{null,null,null,null,null},result.Rows[0].Cells[1]);
        Assert.Equal(new[]{"12.857143","45","350","305","395"},result.GrandTotals);
        Assert.Equal(result.GrandTotals.ToArray(),result.ColumnTotals[0].ToArray());
    }

    [Fact]
    public void FormulaUsesUnroundedAverageAndRoundsOnlyFinalResult()
    {
        var (schema,def)=Setup();
        var avg=def.Measures[2];var count=def.Measures[3];
        def=def with{Measures=new[]{avg,count,Calc("بازسازی مجموع",Op("multiply",Ref(avg),Ref(count))),
            Calc("منفی",Op("divide",Num("-1"),Num("2000000")))}};
        var result=ReportAdvancedPivotContract.Evaluate(schema,def,new[]{
            new[]{"A","X","1","1"},new[]{"A","X","0","1"},new[]{"A","X","0","1"}});
        Assert.Equal(new[]{"0.333333","3","1","-0.000001"},result.GrandTotals);
        var empty=ReportAdvancedPivotContract.Evaluate(schema,def,Array.Empty<string?[]>());
        Assert.Equal(new string?[]{null,"0",null,"-0.000001"},empty.GrandTotals);
    }

    [Fact]
    public void RejectsUnknownAndCalculatedReferencesMalformedNodesAndExcessiveDepth()
    {
        var (schema,def)=Setup();
        var a=def.Measures[0];
        var other=Calc("دیگر",Ref(a));
        var self=Guid.NewGuid();
        var deep=Ref(a);
        for(var i=0;i<8;i++)deep=Op("add",deep,Num("1"));
        foreach(var bad in new[]{
            new ReportPivotFormula("measure",MeasureGuid:Guid.NewGuid()),
            Ref(other),new ReportPivotFormula("measure",MeasureGuid:self),
            new ReportPivotFormula("measure",MeasureGuid:a.MeasureGuid,Constant:"1"),
            new ReportPivotFormula("add",Left:Ref(a)),
            Num("1e3"),Num("0.000000001"),Num("1."),Num(" 1"),Num("99999999999999999999999999999"),
            new ReportPivotFormula("eval",Constant:"1"),deep})
        {
            var formula=new ReportPivotMeasure(self,"فرمول","formula",Formula:bad);
            Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Freeze(schema,
                def with{Measures=new[]{a,other,formula}}));
        }
        Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Freeze(schema,def with{
            Measures=new[]{a with{Formula=Num("1")}}}));
        Assert.Throws<ServiceExeption>(()=>ReportAdvancedPivotContract.Freeze(schema,def with{
            Measures=new[]{a with{Operation="formula",Formula=Num("1")}}}));
    }
}
