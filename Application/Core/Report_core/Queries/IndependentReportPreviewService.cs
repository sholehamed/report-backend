using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentDatasetPreview(Guid DatasetGuid,string Label,
    IReadOnlyList<CustomQueryVerifiedColumn> Columns,IReadOnlyList<IReadOnlyList<string?>> Rows,bool HasMore)
{
    public int PreviewLimit=>100;
}

public sealed record IndependentReportPreview(Guid Guid,string Name,IReadOnlyList<IndependentDatasetPreview> Datasets)
{
    public bool MetadataVerified=>true;
    public int PreviewLimitPerDataset=>100;
    public int TotalPreviewLimit=>800;
}

public sealed record IndependentRenderedTable(CompiledTableLayout Header,ReportTableFooter? Footer,TableGrouping? Grouping,
    IReadOnlyList<TableFooterValue> Cells,IReadOnlyList<TableGroupSubtotal> Groups);
public sealed record IndependentRenderedExpressionColumn(Guid CellGuid,string Label,string ValueType)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LayoutConditionalFormat? ConditionalFormat{get;init;}
}
public sealed record IndependentRenderedExpression(Guid DatasetGuid,string Scope,bool Complete,int RowsRead,bool HasMore,
    IReadOnlyList<IndependentRenderedExpressionColumn> Columns,IReadOnlyList<IReadOnlyList<LayoutExpressionValue>> Rows,
    IReadOnlyList<LayoutExpressionValue> Values);
public sealed record IndependentRenderedPivot(ReportAdvancedPivotDefinition Definition,ReportAdvancedPivotResult Result);
public sealed record IndependentLayoutPreview(Guid ReportGuid,Guid? RevisionGuid,IndependentReportPreview Preview,
    IReadOnlyList<IndependentRenderedTable> Tables)
{
    // Presentation only; never expose the saved AST, bindings or effective parameters.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IndependentRenderedExpression>? Expressions{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IndependentVisualLayout? VisualLayout{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IndependentRenderedPivot>? VisualPivots{get;init;}
    // Saved Pivot matrices are part of the normal executed report even without a visual block.
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IndependentRenderedPivot>? Pivots{get;init;}
}

// Private authoring preview: computed values only, no raw row/parameter snapshot.
public sealed record IndependentExpressionPreview(Guid ReportGuid,Guid DatasetGuid,string Scope,bool Complete,int RowsRead,bool HasMore,
    IReadOnlyList<LayoutExpressionBindingInfo> Symbols,IReadOnlyList<IReadOnlyList<LayoutExpressionValue>> Rows,
    IReadOnlyList<LayoutExpressionValue> Values);

// Proposed semantic table/footer definitions only; the server establishes the actual data scope.
public sealed record IndependentFooterRequest(ReportTableLayout Table,ReportTableFooter Footer,TableGrouping? Grouping=null);
public sealed record IndependentFooterTotal(Guid TableGuid,Guid DatasetGuid,IReadOnlyList<TableFooterValue> Cells);
public sealed record IndependentFooterTotals(Guid Guid,IReadOnlyList<IndependentFooterTotal> Tables);
public sealed record IndependentGroupedFooterTotal(Guid TableGuid,Guid DatasetGuid,Guid GroupingGuid,IReadOnlyList<TableGroupSubtotal> Groups);
public sealed record IndependentGroupedFooterTotals(Guid Guid,IReadOnlyList<IndependentGroupedFooterTotal> Tables);

// Internal author-only preview. Input is a saved report ID and logical parameter values, never SQL or a route map.
public sealed class IndependentReportPreviewService(IndependentReportDesignStore store,
    IndependentDatasetSourceResolver resolver,QueryReportDesignService queryDesigns,
    ComposedReportDesignService composedDesigns,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    ReportParameterTableLookup lookup,ReportParameterQueryLookup queryLookup)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("پیش‌نمایش مجموعه داده‌های مستقل در دسترس نیست یا ساختار آن تغییر کرده است.");

    public async Task<IndependentReportPreview> Preview(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        CancellationToken ct=default)
        =>(await ReadPreview(id,supplied,null,ct)).Preview;

    // Authoring preview only: execute the selected saved dataset under the
    // normal parameter and permission checks, without returning its raw rows.
    public async Task<ReportPivotResult> PreviewPivot(Guid id,ReportPivotDefinition definition,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        if(definition==null||!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview"))throw Denied();
        ReportPivotResult? output=null;
        await ReadPreview(id,supplied,null,ct,pivotDataset:definition.DatasetGuid,
            validatePivot:schema=>definition=ReportPivotContract.Freeze(schema,definition),
            evaluatePivot:(schema,rows,token)=>output=ReportPivotContract.Evaluate(schema,definition,rows,token));
        return output??throw Denied();
    }

    public async Task<ReportAdvancedPivotResult> PreviewAdvancedPivot(Guid id,ReportAdvancedPivotDefinition definition,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        if(definition==null||!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview"))throw Denied();
        ReportAdvancedPivotResult? output=null;
        await ReadPreview(id,supplied,null,ct,pivotDataset:definition.DatasetGuid,
            validatePivot:schema=>definition=ReportAdvancedPivotContract.Freeze(schema,definition),
            evaluatePivot:(schema,rows,token)=>output=ReportAdvancedPivotContract.Evaluate(schema,definition,rows,token));
        return output??throw Denied();
    }

    // Draft expressions use the same verified source/parameter/permission path as
    // normal independent previews. Never accept a raw dataset or symbol catalog.
    internal async Task<IndependentExpressionPreview> PreviewExpressions(Guid id,LayoutExpressionProgram requested,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(requested==null||!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
        try
        {
            var json=JsonSerializer.Serialize(requested,Json);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            var frozen=JsonSerializer.Deserialize<LayoutExpressionProgram>(json,Json)??throw Denied();
            IndependentExpressionPreview? output=null;
            await ReadPreview(id,supplied,null,ct,expressionProgram:frozen,receiveExpressions:result=>output=result);
            return output??throw Denied();
        }
        catch(JsonException){throw Denied();}
    }

    // Only the scoped saved-layout runtime supplies the persisted document.
    internal Task<IndependentLayoutPreview> PreviewSavedLayout(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IndependentSavedLayout? layout,bool renderVisual,CancellationToken ct)
        =>ReadPreview(id,supplied,layout,ct,renderVisual:renderVisual);

    internal Task<IndependentLayoutPreview> ReadForExport(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IndependentSavedLayout? layout,List<IndependentExportDataset> datasets,CancellationToken ct)
        =>ReadPreview(id,supplied,layout,ct,datasets);

    private async Task<IndependentLayoutPreview> ReadPreview(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IndependentSavedLayout? layout,CancellationToken ct,List<IndependentExportDataset>? export=null,
        Guid? pivotDataset=null,Action<IndependentDatasetSchema>? validatePivot=null,
        Action<IndependentDatasetSchema,IReadOnlyList<IReadOnlyList<string?>>,CancellationToken>? evaluatePivot=null,
        LayoutExpressionProgram? expressionProgram=null,Action<IndependentExpressionPreview>? receiveExpressions=null,bool renderVisual=false)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||supplied?.Count>100)throw Denied();
            IReadOnlyList<ReportParameterInput>? inputs=null;
            if(supplied!=null)
            {
                var json=JsonSerializer.Serialize(supplied,Json);
                if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
                inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json)??throw Denied();
            }
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();

            // Validate every source, parameter and saved schema before the first data preview.
            var saved=await store.Open(id,inputs,token);
            if(layout!=null&&(layout.ReportGuid!=id||layout.RevisionGuid==Guid.Empty))throw Denied();
            var document=layout==null?null:IndependentReportLayoutContract.Freeze(saved,layout.Document);
            if(pivotDataset.HasValue)
            {
                if(validatePivot==null||evaluatePivot==null||layout!=null||export!=null)throw Denied();
                var schema=saved.Schemas.SingleOrDefault(s=>s.DatasetGuid==pivotDataset.Value)??throw Denied();
                validatePivot(schema);
            }
            ReportLayoutExpressionBindingContract.Plan? expressionPlan=null;
            if(expressionProgram!=null||receiveExpressions!=null)
            {
                if(expressionProgram==null||receiveExpressions==null||layout!=null||export!=null||pivotDataset.HasValue||
                    !configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
                expressionPlan=ReportLayoutExpressionBindingContract.Compile(saved,expressionProgram,token);
            }
            var visual=renderVisual?document?.VisualLayout??throw Denied():null;
            if(visual!=null)IndependentVisualLayoutContract.RequireSources(document!);
            var renderPivotIds=visual!=null
                ?visual.Blocks.Where(b=>b.Kind is "pivot" or "pivotChart").Select(b=>b.DatasetGuid!.Value).ToHashSet()
                :export==null&&configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")
                    ?(document?.Pivots??Array.Empty<ReportAdvancedPivotDefinition>()).Select(p=>p.DatasetGuid).ToHashSet()
                    :new HashSet<Guid>();
            var visualExpressions=visual?.Blocks.Any(b=>b.Kind is "rowExpressions" or "datasetExpressions")==true;
            var renderedPivots=new List<IndependentRenderedPivot>();
            // The persisted layout is already revision-owned and revalidated. Compute
            // its formulas from the very same authorized snapshot used by the tables.
            if(export!=null&&document?.Expressions?.Count>0&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))
                throw Denied();
            var renderedPlans=configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions")
                ?(document?.Expressions??Array.Empty<LayoutExpressionProgram>()).Select(p=>ReportLayoutExpressionBindingContract.Compile(saved,p,token)).ToArray()
                :Array.Empty<ReportLayoutExpressionBindingContract.Plan>();
            var renderedExpressions=new List<IndependentRenderedExpression>();
            long expressionBytes=0;
            var selectedDataset=pivotDataset??expressionProgram?.DatasetGuid;
            var needsComplete=export!=null||pivotDataset.HasValue||renderPivotIds.Count>0||expressionPlan?.RequiresComplete==true||
                renderedPlans.Any(p=>p.RequiresComplete)||document?.Tables.Any(t=>t.Footer?.Scope is "dataset" or "group")==true;
            void RequireComplete()
            {
                if(needsComplete&&!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
                if((pivotDataset.HasValue||renderPivotIds.Count>0)&&!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview"))throw Denied();
                if(renderVisual&&!configuration.GetValue<bool>("Report:EnableIndependentVisualLayout"))throw Denied();
                if(visualExpressions&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
                if((expressionPlan!=null||renderedPlans.Length>0)&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
            }
            RequireComplete();
            var source=await resolver.Reopen(saved.Identity,token);
            if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            var bound=await ReportParameterLookupBinding.Bind(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                saved.Parameters,inputs,org,configuration,lookup,queryLookup,token,
                configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups"));
            var routes=source.TargetCatalog.Routes;
            IReadOnlyDictionary<string,string?> Values(Guid target)
                =>bound.SqlValues.TryGetValue(target,out var values)?values:new Dictionary<string,string?>();
            var results=new List<IndependentDatasetPreview>();
            var totalRows=0;
            var completeRows=0;
            var groupCells=0;
            long exportBytes=0;
            long exportCells=0;
            var rendered=new Dictionary<Guid,IndependentRenderedTable>();
            foreach(var dataset in source.Identity.Manifest.Datasets)
            {
                token.ThrowIfCancellationRequested();
                if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                if(selectedDataset.HasValue&&dataset.DatasetGuid!=selectedDataset.Value)continue;
                var local=routes.Where(r=>r.DatasetGuid==dataset.DatasetGuid).ToArray();
                var expected=saved.Schemas.Single(s=>s.DatasetGuid==dataset.DatasetGuid);
                var table=document?.Tables.SingleOrDefault(t=>t.Table.DatasetGuid==dataset.DatasetGuid);
                var datasetPlans=renderedPlans.Where(p=>p.Program.DatasetGuid==dataset.DatasetGuid).ToArray();
                var complete=export!=null||pivotDataset.HasValue||renderPivotIds.Contains(dataset.DatasetGuid)||expressionPlan?.RequiresComplete==true||
                    datasetPlans.Any(p=>p.RequiresComplete)||table?.Footer?.Scope is "dataset" or "group";
                RequireComplete();
                IReadOnlyList<CustomQueryVerifiedColumn> columns;
                IReadOnlyList<IReadOnlyList<string?>> rows;
                bool hasMore;
                if(dataset.SourceKind=="query")
                {
                    if(local.Length!=1||local[0].TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                    if(complete)
                    {
                        var result=await queryDesigns.ReadComplete(dataset.DesignGuid,Values(local[0].TargetInstanceGuid),token);
                        if(result.Design.Guid!=dataset.DesignGuid||result.Design.RevisionGuid!=local[0].RevisionGuid)throw Denied();
                        columns=result.Design.SelectedOrdinals.Select((n,i)=>result.Design.Columns[n-1] with{Ordinal=i+1}).ToArray();
                        rows=result.Rows;hasMore=rows.Count>100;
                    }
                    else
                    {
                        var result=await queryDesigns.Preview(dataset.DesignGuid,Values(local[0].TargetInstanceGuid),token);
                        if(result.Design.Guid!=dataset.DesignGuid||result.Design.RevisionGuid!=local[0].RevisionGuid)throw Denied();
                        columns=result.Design.SelectedOrdinals.Select((n,i)=>result.Design.Columns[n-1] with{Ordinal=i+1}).ToArray();
                        rows=result.Rows;hasMore=result.HasMore;
                    }
                }
                else
                {
                    var opened=await composedDesigns.Open(dataset.DesignGuid,token);
                    var definition=opened.Definition;
                    var used=new HashSet<Guid>();
                    IReadOnlyDictionary<string,string?> Side(CompositionSourceDefinition side)
                    {
                        if(side.Kind=="table")
                        {
                            if(local.Any(r=>r.SourceInstanceGuid==side.InstanceGuid))throw Denied();
                            return new Dictionary<string,string?>();
                        }
                        var matches=local.Where(r=>r.SourceInstanceGuid==side.InstanceGuid&&r.RevisionGuid==side.RevisionGuid).ToArray();
                        if(side.Kind!="query"||matches.Length!=1||!used.Add(matches[0].TargetInstanceGuid))throw Denied();
                        return Values(matches[0].TargetInstanceGuid);
                    }
                    var values=new CompositionRuntimeValues(Side(definition.Left),Side(definition.Right));
                    if(used.Count!=local.Length)throw Denied();
                    if(complete)
                    {
                        var result=await composedDesigns.ReadComplete(dataset.DesignGuid,values,token);
                        if(result.Design.Guid!=dataset.DesignGuid||
                            JsonSerializer.Serialize(result.Design.Definition,Json)!=JsonSerializer.Serialize(definition,Json))throw Denied();
                        columns=result.Design.Columns;rows=result.Rows;hasMore=rows.Count>100;
                    }
                    else
                    {
                        var result=await composedDesigns.Preview(dataset.DesignGuid,values,token);
                        if(result.Design.Guid!=dataset.DesignGuid||
                            JsonSerializer.Serialize(result.Design.Definition,Json)!=JsonSerializer.Serialize(definition,Json))throw Denied();
                        columns=result.Design.Columns;rows=result.Rows;hasMore=result.HasMore;
                    }
                }
                if(!expected.Columns.SequenceEqual(columns)||rows.Count>(complete?ReportTableFooterContract.MaxRows:100)||
                    rows.Any(r=>r==null||r.Count!=columns.Count))throw Denied();
                if(complete){completeRows+=rows.Count;if(completeRows>20_000)throw Denied();}
                if(pivotDataset.HasValue)
                {
                    RequireComplete();
                    if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                    evaluatePivot!(expected,rows,token);
                    continue;
                }
                if(expressionPlan!=null)
                {
                    RequireComplete();
                    if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                    var prepared=expressionPlan.Prepare(saved.Guid,expected,rows,complete||!hasMore,bound,token);
                    var computed=new List<IReadOnlyList<LayoutExpressionValue>>();
                    IReadOnlyList<LayoutExpressionValue> values=Array.Empty<LayoutExpressionValue>();
                    long bytes=0;
                    IReadOnlyList<LayoutExpressionValue> Evaluate(int? index)
                    {
                        var cells=prepared.Evaluate(index,token);
                        foreach(var cell in cells)
                        {
                            bytes+=Encoding.UTF8.GetByteCount(cell.Value??"")+128L;
                            if(bytes>2_000_000)throw Denied();
                        }
                        return cells;
                    }
                    if(expressionPlan.Program.Scope=="row")
                        for(var i=0;i<Math.Min(rows.Count,100);i++)computed.Add(Evaluate(i));
                    else values=Evaluate(null);
                    receiveExpressions!(new(saved.Guid,expected.DatasetGuid,expressionPlan.Program.Scope,
                        complete||!hasMore,rows.Count,hasMore,expressionPlan.Symbols,computed.AsReadOnly(),values));
                    continue;
                }
                if(renderPivotIds.Contains(dataset.DatasetGuid))
                {
                    RequireComplete();
                    var definition=document!.Pivots!.Single(p=>p.DatasetGuid==dataset.DatasetGuid);
                    renderedPivots.Add(new(definition,ReportAdvancedPivotContract.Evaluate(expected,definition,rows,token)));
                }
                var computedExports=new List<IndependentExportDataset>();
                foreach(var plan in datasetPlans)
                {
                    RequireComplete();
                    if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                    var prepared=plan.Prepare(saved.Guid,expected,rows,complete||!hasMore,bound,token);
                    var computed=new List<IReadOnlyList<LayoutExpressionValue>>();
                    var exported=new List<IReadOnlyList<string?>>();
                    IReadOnlyList<LayoutExpressionValue> values=Array.Empty<LayoutExpressionValue>();
                    var expressionColumns=IndependentExpressionExportPresentation.Columns(plan.Program);
                    IReadOnlyList<LayoutExpressionValue> Evaluate(int? index)
                    {
                        var cells=prepared.Evaluate(index,token);
                        if(index==null||index<100)
                            foreach(var cell in cells)
                            {
                                expressionBytes+=Encoding.UTF8.GetByteCount(cell.Value??"")+128L;
                                if(expressionBytes>2_000_000)throw Denied();
                            }
                        if(export!=null)
                        {
                            var output=expressionColumns.Select(c=>cells.Single(v=>v.CellGuid==c.CellGuid).Value).ToArray();
                            exportCells+=output.Length;if(exportCells>500_000)throw Denied();
                            foreach(var cell in output)
                            {
                                exportBytes+=cell==null?4:Encoding.UTF8.GetByteCount(cell)+2L;
                                if(exportBytes>8_000_000)throw Denied();
                            }
                            exported.Add(Array.AsReadOnly(output));
                        }
                        return cells;
                    }
                    if(plan.Program.Scope=="row")
                        for(var i=0;i<(export==null?Math.Min(rows.Count,100):rows.Count);i++)
                        {
                            var row=Evaluate(i);if(i<100)computed.Add(row);
                        }
                    else values=Evaluate(null);
                    renderedExpressions.Add(new(dataset.DatasetGuid,plan.Program.Scope,complete||!hasMore,
                        rows.Count,hasMore,expressionColumns,computed.AsReadOnly(),values));
                    if(export!=null)
                    {
                        var section=IndependentExpressionExportPresentation.Section(Guid.NewGuid(),dataset.Label,plan.Program.Scope,expressionColumns);
                        computedExports.Add(new(section.DatasetGuid,section.Label,section.Columns,exported.AsReadOnly(),null,Math.Min(100,exported.Count))
                            {Calculated=true,ToneRules=section.ToneRules});
                    }
                }
                var sample=Array.AsReadOnly(rows.Take(100).Select(r=>(IReadOnlyList<string?>)Array.AsReadOnly(r.ToArray())).ToArray());
                if(complete&&sample.Sum(row=>row.Sum(value=>(long)(value?.Length??0)))>250_000)throw Denied();
                totalRows+=sample.Count;
                if(totalRows>800)throw Denied();
                results.Add(new(dataset.DatasetGuid,dataset.Label,expected.Columns,sample,hasMore));
                if(table!=null)
                {
                    var header=ReportTableLayoutContract.Compile(table.Table,expected);
                    IReadOnlyList<TableFooterValue> cells=Array.Empty<TableFooterValue>();
                    IReadOnlyList<TableGroupSubtotal> groups=Array.Empty<TableGroupSubtotal>();
                    if(table.Footer is { } footer)
                    {
                        if(footer.Scope=="group")
                        {
                            groups=ReportTableGroupingContract.Evaluate(header.Layout,expected,table.Grouping!,footer,
                                new TableFooterSnapshot(dataset.DatasetGuid,"dataset",null,true,rows),token);
                            groupCells+=groups.Sum(g=>g.Cells.Count);
                            if(groupCells>16_384)throw Denied();
                        }
                        else cells=ReportTableFooterContract.Evaluate(header.Layout,expected,footer,
                            new TableFooterSnapshot(dataset.DatasetGuid,footer.Scope,null,complete||!hasMore,
                                footer.Scope=="visibleRows"?sample:complete?rows:sample)).Cells;
                    }
                    rendered.Add(table.Table.TableGuid,new(header,table.Footer,table.Grouping,cells,groups));
                }
                if(export!=null)
                {
                    var presentation=table==null?null:rendered[table.Table.TableGuid];
                    var ordinals=presentation==null?columns.Select(c=>c.Ordinal).ToArray():
                        presentation.Header.Layout.Columns.Select(c=>c.Field.Ordinal).ToArray();
                    var projectedColumns=Array.AsReadOnly(ordinals.Select(n=>columns[n-1]).ToArray());
                    exportCells+=(long)rows.Count*ordinals.Length;
                    if(exportCells>500_000)throw Denied();
                    var projected=new List<IReadOnlyList<string?>>(rows.Count);
                    foreach(var row in rows)
                    {
                        token.ThrowIfCancellationRequested();
                        var values=ordinals.Select(n=>row[n-1]).ToArray();
                        // Bound the retained payload even across multiple datasets.
                        foreach(var value in values)
                        {
                            exportBytes+=value==null?4:Encoding.UTF8.GetByteCount(value)+2L;
                            if(exportBytes>8_000_000)throw Denied();
                        }
                        projected.Add(Array.AsReadOnly(values));
                    }
                    export.Add(new(dataset.DatasetGuid,dataset.Label,projectedColumns,projected.AsReadOnly(),presentation,sample.Count));
                    export.AddRange(computedExports);
                }
            }
            token.ThrowIfCancellationRequested();
            // Revalidate the persisted definition and schema as well as all source revisions.
            if(selectedDataset.HasValue||renderedPlans.Length>0||renderVisual)
            {
                var reopened=await store.Open(id,inputs,token);
                if(reopened.Guid!=saved.Guid||
                    JsonSerializer.Serialize(reopened.Identity,Json)!=JsonSerializer.Serialize(saved.Identity,Json)||
                    JsonSerializer.Serialize(reopened.Parameters,Json)!=JsonSerializer.Serialize(saved.Parameters,Json)||
                    JsonSerializer.Serialize(reopened.Schemas,Json)!=JsonSerializer.Serialize(saved.Schemas,Json))throw Denied();
            }
            // The final identity and scope check precedes returning any result; no partial success response.
            var refreshed=await resolver.Reopen(saved.Identity,token);
            if(!refreshed.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets)||
                policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            token.ThrowIfCancellationRequested();
            RequireComplete();
            if(renderedExpressions.Count!=renderedPlans.Length||renderedPivots.Count!=renderPivotIds.Count)throw Denied();
            return new IndependentLayoutPreview(saved.Guid,layout?.RevisionGuid,new(saved.Guid,saved.Name,results.AsReadOnly()),
                Array.AsReadOnly(document?.Tables.Select(t=>rendered[t.Table.TableGuid]).ToArray()??Array.Empty<IndependentRenderedTable>()))
                {Expressions=renderedExpressions.Count==0?null:renderedExpressions.AsReadOnly(),
                    VisualLayout=visual,VisualPivots=visual==null?null:renderedPivots.AsReadOnly(),
                    Pivots=visual==null&&renderedPivots.Count>0?renderedPivots.AsReadOnly():null};
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
    // Authoring-only aggregate orchestration. No endpoint, full rows or route maps are returned.
    public async Task<IndependentFooterTotals> EvaluateDatasetFooters(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IReadOnlyList<IndependentFooterRequest> requested,CancellationToken ct=default)
    {
        var result=await EvaluateFooters(id,supplied,requested,false,ct);
        return new(result.Guid,result.Tables);
    }

    public async Task<IndependentGroupedFooterTotals> EvaluateGroupFooters(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IReadOnlyList<IndependentFooterRequest> requested,CancellationToken ct=default)
    {
        var result=await EvaluateFooters(id,supplied,requested,true,ct);
        return new(result.Guid,result.GroupedTables);
    }

    private async Task<(Guid Guid,IReadOnlyList<IndependentFooterTotal> Tables,IReadOnlyList<IndependentGroupedFooterTotal> GroupedTables)>
        EvaluateFooters(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        IReadOnlyList<IndependentFooterRequest> requested,bool grouped,CancellationToken ct)
    {
        void RequireTotals()
        {
            if(!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals")||
                !configuration.GetValue<bool>("Report:EnableIndependentDatasetDesigns")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        }
        RequireTotals();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||supplied?.Count>100||requested==null||
                requested.Count is <1 or >IndependentDatasetContract.MaxDatasets)throw Denied();
            var inputJson=JsonSerializer.Serialize(supplied,Json);
            var requestJson=JsonSerializer.Serialize(requested,Json);
            if((long)Encoding.UTF8.GetByteCount(inputJson)+Encoding.UTF8.GetByteCount(requestJson)>1_000_000)throw Denied();
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(inputJson,Json);
            var requests=JsonSerializer.Deserialize<IndependentFooterRequest[]>(requestJson,Json)??throw Denied();
            if(requests.Length is <1 or >IndependentDatasetContract.MaxDatasets||
                requests.Any(r=>r==null||r.Table==null||r.Footer==null||
                    (grouped?(r.Grouping==null||r.Footer.Scope!="group"||r.Footer.GroupGuid!=r.Grouping.GroupingGuid):
                        (r.Grouping!=null||r.Footer.Scope!="dataset"||r.Footer.GroupGuid.HasValue)))||
                requests.Select(r=>r.Table.TableGuid).Distinct().Count()!=requests.Length||
                requests.Select(r=>r.Table.DatasetGuid).Distinct().Count()!=requests.Length)throw Denied();

            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
            async Task CheckScope()
            {
                RequireTotals();token.ThrowIfCancellationRequested();
                if(policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
            }

            // Preflight every source and validate every proposed table before complete reads.
            var saved=await store.Open(id,inputs,token);
            var source=await resolver.Reopen(saved.Identity,token);
            await CheckScope();
            var bound=await ReportParameterLookupBinding.Bind(source.Identity.CatalogGuid,source.TargetCatalog.Targets,
                saved.Parameters,inputs,org,configuration,lookup,queryLookup,token,
                configuration.GetValue<bool>("Report:EnableIndependentDatasetLookups"));
            IReadOnlyDictionary<string,string?> Values(Guid target)
                =>bound.SqlValues.TryGetValue(target,out var values)?values:new Dictionary<string,string?>();
            var plans=new List<(IndependentDatasetReference Dataset,IndependentDatasetSchema Schema,ReportTableLayout Table,ReportTableFooter Footer,TableGrouping? Grouping)>();
            foreach(var request in requests)
            {
                token.ThrowIfCancellationRequested();
                var dataset=source.Identity.Manifest.Datasets.SingleOrDefault(d=>d.DatasetGuid==request.Table.DatasetGuid)??throw Denied();
                var schema=saved.Schemas.SingleOrDefault(s=>s.DatasetGuid==dataset.DatasetGuid)??throw Denied();
                var table=ReportTableLayoutContract.Compile(request.Table,schema).Layout;
                // Validate and freeze the footer using an empty complete snapshot. No result from
                // this structural validation is returned or used as an actual total.
                var grouping=grouped?ReportTableGroupingContract.Freeze(table,schema,request.Grouping!):null;
                var footer=ReportTableFooterContract.Evaluate(table,schema,request.Footer,
                    new TableFooterSnapshot(dataset.DatasetGuid,grouped?"group":"dataset",grouping?.GroupingGuid,true,Array.Empty<IReadOnlyList<string?>>())).Footer;
                plans.Add((dataset,schema,table,footer,grouping));
            }

            var results=new List<IndependentFooterTotal>(plans.Count);
            var groupedResults=new List<IndependentGroupedFooterTotal>(plans.Count);
            var totalRows=0;
            var totalGroupCells=0;
            foreach(var (dataset,schema,table,footer,grouping) in plans)
            {
                await CheckScope();
                var local=source.TargetCatalog.Routes.Where(r=>r.DatasetGuid==dataset.DatasetGuid).ToArray();
                IReadOnlyList<CustomQueryVerifiedColumn> columns;
                IReadOnlyList<IReadOnlyList<string?>> rows;
                if(dataset.SourceKind=="query")
                {
                    if(local.Length!=1||local[0].TargetInstanceGuid!=dataset.DatasetGuid)throw Denied();
                    var result=await queryDesigns.ReadComplete(dataset.DesignGuid,Values(local[0].TargetInstanceGuid),token);
                    if(result.Design.Guid!=dataset.DesignGuid||result.Design.RevisionGuid!=local[0].RevisionGuid)throw Denied();
                    columns=result.Design.SelectedOrdinals.Select((n,i)=>result.Design.Columns[n-1] with{Ordinal=i+1}).ToArray();
                    rows=result.Rows;
                }
                else if(dataset.SourceKind=="composition")
                {
                    var opened=await composedDesigns.Open(dataset.DesignGuid,token);
                    var definition=opened.Definition;
                    var used=new HashSet<Guid>();
                    IReadOnlyDictionary<string,string?> Side(CompositionSourceDefinition side)
                    {
                        if(side.Kind=="table")
                        {
                            if(local.Any(r=>r.SourceInstanceGuid==side.InstanceGuid))throw Denied();
                            return new Dictionary<string,string?>();
                        }
                        var matches=local.Where(r=>r.SourceInstanceGuid==side.InstanceGuid&&r.RevisionGuid==side.RevisionGuid).ToArray();
                        if(side.Kind!="query"||matches.Length!=1||!used.Add(matches[0].TargetInstanceGuid))throw Denied();
                        return Values(matches[0].TargetInstanceGuid);
                    }
                    var values=new CompositionRuntimeValues(Side(definition.Left),Side(definition.Right));
                    if(used.Count!=local.Length)throw Denied();
                    var result=await composedDesigns.ReadComplete(dataset.DesignGuid,values,token);
                    if(result.Design.Guid!=dataset.DesignGuid||
                        JsonSerializer.Serialize(result.Design.Definition,Json)!=JsonSerializer.Serialize(definition,Json))throw Denied();
                    columns=result.Design.Columns;rows=result.Rows;
                }
                else throw Denied();
                if(!schema.Columns.SequenceEqual(columns)||rows.Count>ReportTableFooterContract.MaxRows||
                    rows.Any(row=>row==null||row.Count!=columns.Count))throw Denied();
                totalRows+=rows.Count;
                if(totalRows>20_000)throw Denied();
                await CheckScope();
                var snapshot=new TableFooterSnapshot(dataset.DatasetGuid,"dataset",null,true,rows);
                if(grouping==null)
                {
                    var evaluated=ReportTableFooterContract.Evaluate(table,schema,footer,snapshot);
                    results.Add(new(table.TableGuid,dataset.DatasetGuid,evaluated.Cells));
                }
                else
                {
                    var subtotals=ReportTableGroupingContract.Evaluate(table,schema,grouping,footer,snapshot,token);
                    totalGroupCells+=subtotals.Sum(g=>g.Cells.Count);
                    if(totalGroupCells>16_384)throw Denied();
                    groupedResults.Add(new(table.TableGuid,dataset.DatasetGuid,grouping.GroupingGuid,subtotals));
                }
                token.ThrowIfCancellationRequested();
            }

            // Revalidate the whole immutable report and logical inputs, even unrequested sources.
            // There is no transactional snapshot across independent datasets.
            var reopened=await store.Open(id,inputs,token);
            if(reopened.Guid!=saved.Guid||
                JsonSerializer.Serialize(reopened.Identity,Json)!=JsonSerializer.Serialize(saved.Identity,Json)||
                JsonSerializer.Serialize(reopened.Parameters,Json)!=JsonSerializer.Serialize(saved.Parameters,Json)||
                JsonSerializer.Serialize(reopened.Schemas,Json)!=JsonSerializer.Serialize(saved.Schemas,Json))throw Denied();
            var refreshed=await resolver.Reopen(saved.Identity,token);
            if(!refreshed.TargetCatalog.Targets.SequenceEqual(source.TargetCatalog.Targets))throw Denied();
            await CheckScope();
            return (saved.Guid,results.AsReadOnly(),groupedResults.AsReadOnly());
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

}
