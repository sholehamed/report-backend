using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Xunit;

namespace Report.Engine.Tests;

public sealed class ReportLayoutExpressionBindingTests
{
    private static LayoutExpression Ref(Guid id)=>new("reference",ReferenceGuid:id);
    private static LayoutExpression Num(string n)=>new("literal",LiteralType:"number",Literal:n);
    private static LayoutExpression Text(string n)=>new("literal",LiteralType:"text",Literal:n);
    private static LayoutExpression Op(string kind,LayoutExpression a,LayoutExpression? b=null)=>new(kind,Left:a,Right:b);
    private static LayoutExpressionDefinition Cell(string type,LayoutExpression e)=>new(Guid.NewGuid(),"محاسبه",type,e);
    private static ReportParameterBindings Empty=>ReportParameterContract.Bind(new(1,Array.Empty<ReportParameterDefinition>()),
        Array.Empty<ReportParameterTarget>(),null,Guid.NewGuid());
    private static (IndependentReportDesignDto Report,IndependentDatasetSchema Schema,ReportParameterTarget Target,ReportParameterDefinition Parameter) Setup()
    {
        var dataset=Guid.NewGuid();var design=Guid.NewGuid();var revision=Guid.NewGuid();
        var manifest=new IndependentDatasetManifest(1,new[]{new IndependentDatasetReference(dataset,"آزمایش","query",design)});
        var identity=new IndependentDatasetIdentity(1,manifest,Guid.NewGuid(),new[]{new IndependentDatasetTargetRoute(dataset,design,dataset,revision)});
        var schema=new IndependentDatasetSchema(dataset,new[]{
            new CustomQueryVerifiedColumn(1,"پروژه",231,"nvarchar",40,0,0,true),
            new CustomQueryVerifiedColumn(2,"ناموفق",106,"decimal",13,28,8,true),
            new CustomQueryVerifiedColumn(3,"کل",56,"int",4,10,0,true),
            new CustomQueryVerifiedColumn(4,"تأیید",104,"bit",1,1,0,true),
            new CustomQueryVerifiedColumn(5,"تاریخ",40,"date",3,10,0,true)});
        var target=new ReportParameterTarget(new(dataset,"sql",revision,"@threshold"),"integer","single","sql",true,false);
        var p=new ReportParameterDefinition(Guid.NewGuid(),"threshold","integer","single",true,new("حد آستانه","number",0),"free",
            Array.Empty<ReportParameterOption>(),new("value",new[]{"5"}),new[]{target.Binding});
        return (new(Guid.NewGuid(),"گزارش",identity,new(1,new[]{p}),new[]{schema}),schema,target,p);
    }
    private static LayoutExpressionBinding Field(IndependentDatasetSchema s,int ordinal)
        =>new(Guid.NewGuid(),"field",TableLayoutField.From(s.Columns[ordinal-1]));
    private static LayoutExpressionBinding Agg(IndependentDatasetSchema s,string operation,int? ordinal=null)
        =>new(Guid.NewGuid(),"aggregate",ordinal.HasValue?TableLayoutField.From(s.Columns[ordinal.Value-1]):null,Operation:operation);
    private static LayoutExpressionProgram Program(IndependentDatasetSchema s,string scope,LayoutExpressionBinding[] bindings,params LayoutExpressionDefinition[] cells)
        =>new(1,s.DatasetGuid,scope,bindings,cells);
    private static IReadOnlyList<IReadOnlyList<string?>> Rows(params string?[][] rows)=>rows;
    private static string?[] Evaluate(ReportLayoutExpressionBindingContract.Plan plan,IndependentReportDesignDto report,
        IndependentDatasetSchema schema,IReadOnlyList<IReadOnlyList<string?>> rows,bool complete=true,int? row=null,ReportParameterBindings? bound=null)
        =>plan.Evaluate(report.Guid,schema,rows,complete,row,bound??Empty).Select(v=>v.Value).ToArray();

    [Fact]
    public void ConditionalFormatsUseOnlyBooleanCellsFromTheSameProgramAndPreserveValues()
    {
        var (report,schema,_,_)=Setup();
        var field=Field(schema,2);
        var condition=Cell("boolean",Op("gt",Ref(field.SymbolGuid),Num("5")));
        var value=Cell("number",Ref(field.SymbolGuid)) with
        {ConditionalFormat=new(condition.CellGuid,"warning")};
        var program=Program(schema,"row",new[]{field},value,condition);
        var plan=ReportLayoutExpressionBindingContract.Compile(report,program);
        Assert.Equal(value.ConditionalFormat,plan.Program.Definitions.Single(d=>d.CellGuid==value.CellGuid).ConditionalFormat);
        var rows=Rows(new string?[]{"A","6","1",null,null},new string?[]{"B","3","1",null,null},
            new string?[]{"C",null,"1",null,null});
        foreach(var pair in new[]{(0,"true"),(1,"false"),(2,(string?)null)})
        {
            var result=plan.Evaluate(report.Guid,schema,rows,true,pair.Item1,Empty);
            Assert.Equal(pair.Item2,result.Single(v=>v.CellGuid==condition.CellGuid).Value);
            Assert.Equal(rows[pair.Item1][1],result.Single(v=>v.CellGuid==value.CellGuid).Value);
        }
        void Invalid(LayoutConditionalFormat format)=>Assert.Throws<ServiceExeption>(()=>
            ReportLayoutExpressionBindingContract.Compile(report,program with
            {Definitions=new[]{value with{ConditionalFormat=format},condition}}));
        Invalid(new(Guid.NewGuid(),"warning"));
        Invalid(new(value.CellGuid,"warning"));
        Invalid(new(condition.CellGuid,"url(https://example.com)"));
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionBindingContract.Compile(report,program with
        {Definitions=new[]{value with{ConditionalFormat=new(condition.CellGuid,"warning",true)},
            condition with{ConditionalFormat=new(condition.CellGuid,"negative",true)}}}));
    }

    [Fact]
    public void DerivesFieldTypesAndLabelsAndReadsActualBoundParameter()
    {
        var (report,schema,target,p)=Setup();
        var project=Field(schema,1);var score=Field(schema,2);var accepted=Field(schema,4);
        var parameter=new LayoutExpressionBinding(Guid.NewGuid(),"parameter",ParameterId:p.Id);
        var program=Program(schema,"row",new[]{project,score,accepted,parameter},
            Cell("text",Op("concat",Ref(project.SymbolGuid),Text(" - گزارش"))),
            Cell("boolean",Op("gt",Ref(score.SymbolGuid),Ref(parameter.SymbolGuid))),
            Cell("boolean",Ref(accepted.SymbolGuid)));
        var plan=ReportLayoutExpressionBindingContract.Compile(report,program);
        Assert.Equal(new[]{"text","number","boolean","number"},plan.Symbols.Select(s=>s.ValueType));
        Assert.Equal(new[]{"پروژه","ناموفق","تأیید","حد آستانه"},plan.Symbols.Select(s=>s.Label));
        var rows=Rows(new string?[]{"تهران","12.34","20","True",null});
        var defaults=ReportParameterContract.Bind(report.Parameters,new[]{target},null,Guid.NewGuid());
        Assert.Equal(new[]{"تهران - گزارش","true","true"},Evaluate(plan,report,schema,rows,false,0,defaults));
        var supplied=ReportParameterContract.Bind(report.Parameters,new[]{target},new[]{new ReportParameterInput(p.Id,new("value",new[]{"+20"}))},Guid.NewGuid());
        Assert.Equal(new[]{"تهران - گزارش","false","true"},Evaluate(plan,report,schema,rows,false,0,supplied));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,rows,false,0,Empty));
    }

    [Fact]
    public void AggregatesUseCompleteRowsAndExactAverageNotRoundedPreview()
    {
        var (report,schema,_,_)=Setup();
        var failed=Agg(schema,"sum",2);var total=Agg(schema,"sum",3);var avg=Agg(schema,"avg",2);var count=Agg(schema,"count",2);
        var all=Agg(schema,"countRows");var min=Agg(schema,"min",2);var max=Agg(schema,"max",2);
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"dataset",new[]{failed,total,avg,count,all,min,max},
            Cell("number",Op("multiply",Op("divide",Ref(failed.SymbolGuid),Ref(total.SymbolGuid)),Num("100"))),
            Cell("number",Op("multiply",Ref(avg.SymbolGuid),Ref(count.SymbolGuid))),
            Cell("number",Ref(all.SymbolGuid)),Cell("number",Ref(count.SymbolGuid)),
            Cell("number",Ref(min.SymbolGuid)),Cell("number",Ref(max.SymbolGuid))));
        var rows=Rows(new string?[]{"A","1","1",null,null},new string?[]{"B","0","2",null,null},
            new string?[]{"C","0","3",null,null},new string?[]{"D",null,"1",null,null});
        Assert.True(plan.RequiresComplete);
        Assert.Equal(new[]{"14.285714","1","4","3","0","1"},Evaluate(plan,report,schema,rows));
        Assert.Equal(new string?[]{null,null,"0","0",null,null},Evaluate(plan,report,schema,Rows()));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,rows,false));
        var many=Enumerable.Range(0,104).Select(_=>new string?[]{"A","1","2",null,null}).ToArray();
        Assert.Equal(new[]{"50","104","104","104","1","1"},Evaluate(plan,report,schema,many));
    }

    [Fact]
    public async Task StreamingExpressionsReplayAllRowsAndRetainExactDatasetAggregates()
    {
        var (report,schema,_,_)=Setup();
        var field=Field(schema,2);var count=Agg(schema,"countRows");
        var value=Cell("number",Op("add",Ref(field.SymbolGuid),Ref(count.SymbolGuid)));
        var condition=Cell("boolean",Op("gt",Ref(field.SymbolGuid),Num("1")));
        value=value with{ConditionalFormat=new(condition.CellGuid,"warning")};
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"row",new[]{field,count},value,condition));
        const int length=10_104;
        var passes=0;var emitted=0;
        async Task<long> Replay(Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
        {
            passes++;
            for(var i=0;i<length;i++)await sink(new string?[]{"A","1.23","1",null,null},ct);
            return length;
        }
        var section=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),"آزمایش","row",
            IndependentExpressionExportPresentation.Columns(plan.Program));
        var actual=await plan.RenderStreaming(Empty,length,Replay,(row,_)=>{
            Assert.Equal(new[]{"10105.23","true"},row);
            Assert.Equal("warning",IndependentExpressionExportPresentation.Tone(section.ToneRules,row,0));
            Assert.Null(IndependentExpressionExportPresentation.Tone(section.ToneRules,row,1));
            emitted++;
            return ValueTask.CompletedTask;
        },default);
        Assert.Equal((long)length,actual);
        Assert.Equal(length,emitted);
        Assert.Equal(2,passes);
        await Assert.ThrowsAsync<ServiceExeption>(()=>plan.RenderStreaming(Empty,length+1,Replay,
            (_,_)=>ValueTask.CompletedTask,default));

        var summary=ReportLayoutExpressionBindingContract.Compile(report,
            Program(schema,"dataset",new[]{count},Cell("number",Ref(count.SymbolGuid))));
        Assert.Equal(1L,await summary.RenderStreaming(Empty,0,(_,_)=>Task.FromResult(0L),(row,_)=>{
            Assert.Equal(new[]{"0"},row);return ValueTask.CompletedTask;
        },default));
    }

    [Fact]
    public void ComputedExportSectionsPreserveValuesAndConditionalStyles()
    {
        var (report,schema,_,_)=Setup();
        var field=Field(schema,2);
        var condition=Cell("boolean",Op("gt",Ref(field.SymbolGuid),Num("5")));
        var value=Cell("number",Ref(field.SymbolGuid)) with{ConditionalFormat=new(condition.CellGuid,"warning")};
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"row",new[]{field},value,condition));
        var section=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),"آزمایش","row",
            IndependentExpressionExportPresentation.Columns(plan.Program));
        var raw=new IndependentExportDataset(schema.DatasetGuid,"آزمایش",schema.Columns,
            Rows(new string?[]{"A","6","1",null,null}),null,1);
        var computed=new IndependentExportDataset(section.DatasetGuid,section.Label,section.Columns,
            Rows(new string?[]{"6","true"}),null,1){Calculated=true,ToneRules=section.ToneRules};
        var snapshot=new IndependentExportSnapshot(report.Guid,"گزارش",Guid.NewGuid(),new[]{raw,computed});
        var pdf=IndependentReportPdfDocument.Build(snapshot);
        Assert.Equal(2,pdf.Datasets.Count);
        using var html=new StringWriter();
        IndependentReportPrintHtml.Write(pdf,html);
        Assert.Contains("class=\"start warning\"",html.ToString());
        using var xlsx=new System.IO.Compression.ZipArchive(new MemoryStream(IndependentReportExcel.Render(snapshot)));
        using var sheet=new StreamReader(xlsx.GetEntry("xl/worksheets/sheet3.xml")!.Open());
        var xml=System.Xml.Linq.XDocument.Parse(sheet.ReadToEnd());
        var cell=xml.Descendants().Single(e=>e.Name.LocalName=="c"&&(string?)e.Attribute("r")=="A2");
        Assert.Equal("7",(string?)cell.Attribute("s"));
        using var csv=new System.IO.Compression.ZipArchive(new MemoryStream(IndependentReportCsvArchive.Render(snapshot)));
        Assert.Contains(csv.Entries,e=>e.FullName.EndsWith(".csv"));
    }

    [Fact]
    public void RejectsUnknownDatasetForbiddenFieldShapeAndUnsupportedTypes()
    {
        var (report,schema,_,p)=Setup();
        var field=Field(schema,2);
        void Invalid(LayoutExpressionBinding binding,string scope="row")=>Assert.Throws<ServiceExeption>(()=>
            ReportLayoutExpressionBindingContract.Compile(report,Program(schema,scope,new[]{binding},Cell("number",Ref(binding.SymbolGuid)))));
        Invalid(field with{Field=field.Field! with{Ordinal=99}});
        Invalid(field with{Field=field.Field! with{Scale=2}});
        Invalid(Field(schema,5));
        Invalid(field,"dataset");
        Invalid(field with{ParameterId=p.Id});
        Invalid(Agg(schema,"sum",1));
        Invalid(Agg(schema,"countRows",2));
        Invalid(Agg(schema,"rawSql",2));
        var program=Program(schema,"row",new[]{field},Cell("number",Ref(field.SymbolGuid)));
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionBindingContract.Compile(report,program with{DatasetGuid=Guid.NewGuid()}));
        Assert.Throws<ServiceExeption>(()=>ReportLayoutExpressionBindingContract.Compile(report,program with{Bindings=new[]{field,field with{SymbolGuid=Guid.NewGuid()}}}));
    }

    [Fact]
    public void RejectsUnapprovedParametersAndUnverifiedRoutes()
    {
        var (report,schema,_,p)=Setup();
        var b=new LayoutExpressionBinding(Guid.NewGuid(),"parameter",ParameterId:p.Id);
        var program=Program(schema,"dataset",new[]{b},Cell("number",Ref(b.SymbolGuid)));
        void Invalid(ReportParameterDefinition parameter)=>Assert.Throws<ServiceExeption>(()=>
            ReportLayoutExpressionBindingContract.Compile(report with{Parameters=new(1,new[]{parameter})},program));
        Invalid(p with{Id=Guid.NewGuid()});
        Invalid(p with{Presentation=p.Presentation with{Visibility="hidden"}});
        Invalid(p with{ValueSource="organization"});
        Invalid(p with{Cardinality="multi"});
        Invalid(p with{Bindings=new[]{p.Bindings[0] with{RevisionGuid=Guid.NewGuid()}}});
        Invalid(p with{Bindings=new[]{p.Bindings[0] with{Kind="filter"}}});
    }

    [Fact]
    public void RejectsSnapshotDriftWrongScopeInvalidValuesAndCancellation()
    {
        var (report,schema,_,_)=Setup();
        var field=Field(schema,2);var rows=Rows(new string?[]{"A","1","2",null,null});
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"row",new[]{field},Cell("number",Ref(field.SymbolGuid))));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report with{Guid=Guid.NewGuid()},schema,rows,true,0));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema with{DatasetGuid=Guid.NewGuid()},rows,true,0));
        var changed=schema.Columns.ToArray();changed[1]=changed[1] with{Label="changed"};
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema with{Columns=changed},rows,true,0));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,rows,true));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,rows,true,1));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,Rows(new[]{"A"}),true,0));
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,Rows(new string?[]{"A","1e3","2",null,null}),true,0));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>plan.Evaluate(report.Guid,schema,rows,true,0,Empty,cts.Token));
    }

    [Fact]
    public void SharedParameterTargetsMustAgreeAndActualNullRemainsNull()
    {
        var (report,schema,target,p)=Setup();
        var second=target with{Binding=target.Binding with{SqlParameter="@second"}};
        p=p with{Required=false,Default=null,Bindings=new[]{target.Binding,second.Binding}};
        target=target with{Required=false};second=second with{Required=false};
        report=report with{Parameters=new(1,new[]{p})};
        var b=new LayoutExpressionBinding(Guid.NewGuid(),"parameter",ParameterId:p.Id);
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"dataset",new[]{b},Cell("number",Ref(b.SymbolGuid))));
        var bound=ReportParameterContract.Bind(report.Parameters,new[]{target,second},null,Guid.NewGuid());
        Assert.Null(Evaluate(plan,report,schema,Rows(),bound:bound).Single());
        bound.SqlValues[schema.DatasetGuid]["@second"]="1";
        Assert.Throws<ServiceExeption>(()=>Evaluate(plan,report,schema,Rows(),bound:bound));
    }

    [Fact]
    public void PreparedExecutionFreezesRowsAndBoundParametersAndReusesCompleteAggregates()
    {
        var (report,schema,target,p)=Setup();
        var field=Field(schema,2);var sum=Agg(schema,"sum",2);var parameter=new LayoutExpressionBinding(Guid.NewGuid(),"parameter",ParameterId:p.Id);
        var plan=ReportLayoutExpressionBindingContract.Compile(report,Program(schema,"row",new[]{field,sum,parameter},
            Cell("number",Op("add",Ref(field.SymbolGuid),Ref(sum.SymbolGuid))),
            Cell("number",Ref(parameter.SymbolGuid))));
        var first=new string?[]{"A","1","2",null,null};
        var second=new string?[]{"B","3","4",null,null};
        var rows=Rows(first,second);
        var bound=ReportParameterContract.Bind(report.Parameters,new[]{target},null,Guid.NewGuid());
        var prepared=plan.Prepare(report.Guid,schema,rows,true,bound);
        first[1]="999";second[1]="999";
        bound.SqlValues[target.Binding.DatasetGuid]["@threshold"]="99";
        Assert.Equal(new[]{"5","5"},prepared.Evaluate(0).Select(v=>v.Value));
        Assert.Equal(new[]{"7","5"},prepared.Evaluate(1).Select(v=>v.Value));
        Assert.Equal(new[]{"5","5"},prepared.Evaluate(0).Select(v=>v.Value));
        Assert.Throws<ServiceExeption>(()=>prepared.Evaluate(null));
        Assert.Throws<ServiceExeption>(()=>prepared.Evaluate(2));
        using var cts=new CancellationTokenSource();cts.Cancel();
        Assert.ThrowsAny<OperationCanceledException>(()=>prepared.Evaluate(0,cts.Token));
    }

    [Fact]
    public void LayoutFreezesProgramsWithoutCrossScopeReferencesOrDuplicateCellIds()
    {
        var (report,schema,_,_)=Setup();
        var field=Field(schema,2);var aggregate=Agg(schema,"sum",2);
        var dataset=Program(schema,"dataset",new[]{aggregate},Cell("number",Ref(aggregate.SymbolGuid)));
        var row=Program(schema,"row",new[]{field},Cell("number",Ref(field.SymbolGuid)));
        var legacy=new IndependentLayoutDocument(1,Array.Empty<IndependentTableDesign>());
        Assert.Null(IndependentReportLayoutContract.Freeze(report,legacy).Expressions);
        Assert.Null(IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=Array.Empty<LayoutExpressionProgram>()}).Expressions);
        var requested=new[]{dataset,row};
        var frozen=IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=requested});
        requested[0]=row;
        Assert.Equal(new[]{"dataset","row"},frozen.Expressions!.Select(p=>p.Scope));
        Assert.Throws<ServiceExeption>(()=>IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=new[]{dataset,dataset}}));
        var duplicateCell=row with{Definitions=new[]{row.Definitions[0] with{CellGuid=dataset.Definitions[0].CellGuid}}};
        Assert.Throws<ServiceExeption>(()=>IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=new[]{dataset,duplicateCell}}));
        var crossScope=row with{Definitions=new[]{Cell("number",Ref(dataset.Definitions[0].CellGuid))}};
        Assert.Throws<ServiceExeption>(()=>IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=new[]{dataset,crossScope}}));
        var badDataset=dataset with{DatasetGuid=Guid.NewGuid()};
        Assert.Throws<ServiceExeption>(()=>IndependentReportLayoutContract.Freeze(report,legacy with{Expressions=new[]{badDataset}}));
    }
}
