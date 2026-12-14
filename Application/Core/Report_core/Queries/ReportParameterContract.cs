using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterPresentation(string Label,string Control,int Order,string? Group=null,string? Help=null,string Visibility="visible");
public sealed record ReportParameterOption(string Value,string Label);
public sealed record ReportParameterValue(string Mode,IReadOnlyList<string> Values);
public sealed record ReportParameterBinding(Guid DatasetGuid,string Kind,Guid? RevisionGuid=null,string? SqlParameter=null,
    Guid? FilterGuid=null,Guid? FieldGuid=null);
public sealed record ReportParameterDefinition(Guid Id,string Key,string Type,string Cardinality,bool Required,
    ReportParameterPresentation Presentation,string ValueSource,IReadOnlyList<ReportParameterOption> Options,
    ReportParameterValue? Default,IReadOnlyList<ReportParameterBinding> Bindings,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ReportParameterTableSource? TableSource=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ReportParameterDependency>? Dependencies=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    ReportParameterQuerySource? QuerySource=null,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyList<ReportParameterQueryBinding>? QueryBindings=null);
public sealed record ReportParameterDocument(int ContractVersion,IReadOnlyList<ReportParameterDefinition> Parameters);
public sealed record ReportParameterInput(Guid ParameterId,ReportParameterValue Value);

// Only server-resolved, currently authorized targets may be supplied. Never accept these descriptors from HTTP.
public sealed record ReportParameterTarget(ReportParameterBinding Binding,string Type,string Cardinality,string Operator,
    bool Required,bool System,IReadOnlyList<string>? AllowedValues=null,string? Label=null,string? SourceLabel=null);
public sealed record ReportParameterBindings(
    IReadOnlyDictionary<Guid,Dictionary<string,string?>> SqlValues,
    IReadOnlyDictionary<Guid,List<RuntimeValue>> FilterValues);

internal sealed record ParameterLookupRequirement(ReportParameterTableSource? Source,IReadOnlyList<string> Values,IReadOnlyList<ParameterCascadeCondition> Conditions,ReportParameterQuerySource? QuerySource=null,IReadOnlyList<QueryLookupInput>? QueryInputs=null);

public static class ReportParameterContract
{
    private static ServiceExeption Denied()=>new("تعریف یا مقدار پارامتر گزارش معتبر نیست.");
    private static bool Id(Guid? id)=>id.HasValue&&id.Value!=Guid.Empty;
    private static bool Text(string? text,int max)=>!string.IsNullOrWhiteSpace(text)&&text.Length<=max;
    private static ReportParameterBinding Normalize(ReportParameterBinding b)
    {
        if(b==null||!Id(b.DatasetGuid))throw Denied();
        if(b.Kind=="sql"&&Id(b.RevisionGuid)&&CustomQueryDraftAnalyzer.ValidParameterName(b.SqlParameter)&&
            b.FilterGuid==null&&b.FieldGuid==null)return b with{SqlParameter=b.SqlParameter!.ToUpperInvariant()};
        if(b.Kind=="filter"&&Id(b.FilterGuid)&&Id(b.FieldGuid)&&b.RevisionGuid==null&&b.SqlParameter==null)return b;
        throw Denied();
    }

    public static IReadOnlyList<ReportParameterTarget> SqlTargets(Guid datasetGuid,Guid revisionGuid,CustomQueryDraft draft,string? sourceLabel=null)
    {
        if(!Id(datasetGuid)||!Id(revisionGuid)||!CustomQueryDraftAnalyzer.Analyze(draft).StructurallyValid)throw Denied();
        return draft.Parameters.Select(p=>new ReportParameterTarget(new(datasetGuid,"sql",revisionGuid,p.Name),
            p.Type,"single","sql",p.Required,p.Source=="system",Label:p.Label,SourceLabel:sourceLabel??draft.Title)).ToArray();
    }

    // Opt-in bridge for existing scalar/manual filters. Dynamic lookups stay on their original path
    // until the new lookup contract is available. The resolved binding must already be authorized.
    public static ReportParameterTarget LegacyTarget(Guid datasetGuid,RuntimeFilter filter,FilterBinding resolved)
    {
        if(filter==null||resolved==null||!Id(datasetGuid)||!Id(filter.Guid)||!Id(filter.FieldGuid)||
            filter.Options==null||filter.LookupLabelFieldGuid.HasValue)throw Denied();
        ReportFilterSql.ValidateFilter(filter,resolved);
        var type=resolved.SqlType switch{
            48 or 52 or 56 or 127=>"integer",
            106 or 108 or 60 or 122=>"decimal",
            167 or 175 or 231 or 239=>"text",
            40 or 42 or 58 or 61=>"date",36=>"identifier",104=>"boolean",_=>throw Denied()};
        var cardinality=filter.Control=="multi"?"multi":filter.Control=="range"?"range":"single";
        var options=filter.Control is "select" or "multi"?filter.Options.Select(o=>o.Value).ToArray():null;
        return new(new(datasetGuid,"filter",FilterGuid:filter.Guid,FieldGuid:filter.FieldGuid),type,cardinality,
            filter.Operator,false,false,options);
    }

    private static void ValidatePresentation(ReportParameterDefinition p)
    {
        var v=p.Presentation;
        if(v==null||!Text(v.Label,256)||v.Order is <0 or >10000||v.Group?.Length>128||v.Help?.Length>1000||
            v.Visibility is not ("visible" or "hidden" or "readonly"))throw Denied();
        var compatible=v.Control switch{
            "text"=>p.Type=="text"&&p.Cardinality=="single",
            "number"=>p.Type is "integer" or "decimal"&&p.Cardinality=="single",
            "boolean"=>p.Type=="boolean"&&p.Cardinality=="single",
            "date"=>p.Type=="date"&&p.Cardinality=="single",
            "datetime"=>p.Type=="datetime"&&p.Cardinality=="single",
            "identifier"=>p.Type=="identifier"&&p.Cardinality=="single",
            "range"=>p.Type is "integer" or "decimal" or "date"&&p.Cardinality=="range",
            "select"=>p.Cardinality=="single",
            "multi"=>p.Cardinality=="multi",_=>false};
        var selection=p.ValueSource is "manual" or "table" or "query";
        if(!compatible||selection&&v.Control is not ("select" or "multi")||
            !selection&&v.Control is "select" or "multi")throw Denied();
        if(p.ValueSource=="organization"&&(p.Type!="identifier"||p.Cardinality!="single"||!p.Required||
            v.Visibility=="visible"||p.Default!=null))throw Denied();
        if(v.Visibility!="visible"&&p.ValueSource!="organization"&&p.Default==null)throw Denied();
    }

    private static object Parse(string type,string value)
    {
        if(value==null)throw Denied();
        return ReportParameterScalar.Parse(type,true,value).Value??throw Denied();
    }

    private static void ValidateValue(ReportParameterDefinition p,ReportParameterValue value,IReadOnlyList<ReportParameterTarget> targets)
    {
        if(value==null||value.Values==null)throw Denied();
        if(value.Mode!="value")
        {
            if(p.Required||targets.Any(t=>t.Required)||value.Values.Count!=0||
                (value.Mode=="null"?targets.Any(t=>t.Binding.Kind!="sql"):
                 value.Mode=="skip"?targets.Any(t=>t.Binding.Kind!="filter"):true))throw Denied();
            return;
        }
        var count=value.Values.Count;
        if(p.Cardinality switch{"single"=>count!=1,"range"=>count!=2,"multi"=>count is <1 or >100,_=>true})throw Denied();
        var parsed=value.Values.Select(v=>Parse(p.Type,v)).ToArray();
        if(p.Cardinality=="range"&&((IComparable)parsed[0]).CompareTo(parsed[1])>0)throw Denied();
        if(p.Cardinality=="multi"&&parsed.Distinct().Count()!=parsed.Length)throw Denied();
        if(p.ValueSource=="manual"&&value.Values.Any(v=>!p.Options.Any(o=>o.Value==v)))throw Denied();
        foreach(var target in targets)
        {
            if(target.AllowedValues!=null&&value.Values.Any(v=>!target.AllowedValues.Contains(v,StringComparer.Ordinal)))throw Denied();
            if(target.Binding.Kind=="filter"&&(value.Values.Any(v=>v.Length>256)||
                p.Type=="date"&&parsed.Any(v=>((DateTime)v).Year==9999)))throw Denied();
        }
    }

    public static ReportParameterBindings Bind(ReportParameterDocument document,IReadOnlyList<ReportParameterTarget> targets,
        IReadOnlyList<ReportParameterInput>? supplied,Guid organization)
        =>BindCore(document,targets,supplied,organization,null);

    internal static (ReportParameterBindings Bindings,IReadOnlyList<ParameterLookupRequirement> Lookups) BindForProfile(
        ReportParameterDocument document,IReadOnlyList<ReportParameterTarget> targets,IReadOnlyList<ReportParameterInput>? supplied,Guid organization)
    {
        var lookups=new List<ParameterLookupRequirement>();
        var bindings=BindCore(document,targets,supplied,organization,lookups);
        return (bindings,lookups);
    }

    // Partial binding is only for option discovery, never for report execution.
    // Bind exactly the requested child and its ancestors against their server-owned targets.
    internal static IReadOnlyList<ParameterLookupRequirement> BindOptionContext(ReportParameterDocument document,
        IReadOnlyList<ReportParameterTarget> targets,Guid childId,IReadOnlyList<ReportParameterInput>? supplied,Guid organization,
        bool allowRoot=false)
    {
        if(childId==Guid.Empty||supplied?.Count>100||targets==null||targets.Count>200)throw Denied();
        IReadOnlyList<ReportParameterDefinition> selected;
        if(allowRoot)
        {
            var ordered=ReportParameterCascade.Order(document);
            var requestedChild=ordered.SingleOrDefault(p=>p.Id==childId)??throw Denied();
            if(requestedChild.Presentation?.Visibility!="visible"||
                requestedChild.ValueSource is not ("table" or "query")||
                ordered.Count(p=>p.ValueSource is "table" or "query")>16)throw Denied();
            if(requestedChild.Dependencies?.Count>0||requestedChild.QueryBindings?.Count>0)
                selected=ReportParameterCascade.OptionContext(document,childId);
            else
            {
                if(supplied?.Count>0)throw Denied();
                supplied=Array.Empty<ReportParameterInput>();
                // Root options are discovery, not execution: a configured default is not an input.
                selected=new[]{requestedChild with{Default=null}};
            }
        }
        else selected=ReportParameterCascade.OptionContext(document,childId);
        if(supplied==null)throw Denied();
        var child=selected[^1];
        var included=selected.Select(p=>p.Id).ToHashSet();
        if(supplied.Any(v=>v==null||v.ParameterId==childId||!included.Contains(v.ParameterId)))throw Denied();
        var requested=new HashSet<ReportParameterBinding>();
        foreach(var p in selected)
        {
            if(p.Bindings==null||p.Bindings.Count is <1 or >32)throw Denied();
            foreach(var binding in p.Bindings)
            {
                var normalized=Normalize(binding);
                if(normalized.Kind!="sql"||!requested.Add(normalized))throw Denied();
            }
        }
        var subset=targets.Where(t=>t!=null&&requested.Contains(Normalize(t.Binding))).ToArray();
        if(subset.Length!=requested.Count)throw Denied();
        var lookups=new List<ParameterLookupRequirement>();
        _=BindCore(new(1,selected),subset,supplied,organization,lookups,allowMissingForOptions:true);
        // Topological order guarantees the requested child is the final lookup.
        if(lookups.Count==0||lookups[^1].Source!=child.TableSource||lookups[^1].QuerySource!=child.QuerySource||lookups[^1].Values.Count!=0)throw Denied();
        return lookups;
    }

    private static ReportParameterBindings BindCore(ReportParameterDocument document,IReadOnlyList<ReportParameterTarget> targets,
        IReadOnlyList<ReportParameterInput>? supplied,Guid organization,List<ParameterLookupRequirement>? lookups,bool allowMissingForOptions=false)
    {
        if(document==null||document.ContractVersion!=1||document.Parameters==null||document.Parameters.Count>100||
            targets==null||targets.Count>200)throw Denied();
        var ordered=ReportParameterCascade.Order(document);
        if(lookups==null&&ordered.Any(p=>p.Dependencies?.Count>0||p.QueryBindings?.Count>0))throw Denied();
        var effective=new Dictionary<Guid,(string Type,string? Value)>();
        var map=new Dictionary<ReportParameterBinding,ReportParameterTarget>();
        foreach(var target in targets)
        {
            if(target==null||!ReportParameterScalar.IsSupported(target.Type)||target.Cardinality is not ("single" or "range" or "multi")||
                target.Binding==null)throw Denied();
            var normalized=Normalize(target.Binding);
            if(normalized.Kind=="sql"&&(target.Cardinality!="single"||target.Operator!="sql"||target.AllowedValues!=null)||
                normalized.Kind=="filter"&&(target.System||
                    (target.Cardinality switch{"multi"=>target.Operator!="in","range"=>target.Operator!="between",
                        _=>target.Operator is not ("eq" or "ne" or "gt" or "gte" or "lt" or "lte" or "contains" or "starts" or "ends")})))throw Denied();
            if(!map.TryAdd(normalized,target))throw Denied();
        }
        // One pinned SQL revision per dataset; no repeated runtime filter ID under different fields.
        if(map.Keys.Where(k=>k.Kind=="sql").GroupBy(k=>k.DatasetGuid).Any(g=>g.Select(k=>k.RevisionGuid).Distinct().Count()!=1)||
            map.Keys.Where(k=>k.Kind=="filter").GroupBy(k=>(k.DatasetGuid,k.FilterGuid)).Any(g=>g.Count()!=1))throw Denied();

        var values=new Dictionary<Guid,ReportParameterValue>();
        foreach(var input in supplied??Array.Empty<ReportParameterInput>())
            if(input==null||!Id(input.ParameterId)||input.Value==null||!values.TryAdd(input.ParameterId,input.Value))throw Denied();
        if(values.Count>100)throw Denied();
        var ids=new HashSet<Guid>();var keys=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var used=new HashSet<ReportParameterBinding>();
        var sql=new Dictionary<Guid,Dictionary<string,string?>>();
        var filters=new Dictionary<Guid,List<RuntimeValue>>();
        foreach(var p in ordered)
        {
            if(p==null||!Id(p.Id)||!ids.Add(p.Id)||!Text(p.Key,64)||!CustomQueryDraftAnalyzer.ValidParameterName("@"+p.Key)||
                !keys.Add(p.Key)||!ReportParameterScalar.IsSupported(p.Type)||p.Cardinality is not ("single" or "range" or "multi")||
                p.ValueSource is not ("free" or "manual" or "organization" or "table" or "query")||p.Options==null||p.Options.Count>100||
                p.Bindings==null||p.Bindings.Count is <1 or >32)throw Denied();
            if(p.ValueSource=="table")
            {
                if(lookups==null||lookups.Count>=16||p.TableSource==null||
                    !Id(p.TableSource.TableGuid)||!Id(p.TableSource.FieldGuid)||p.TableSource.Type!=p.Type||
                    (p.TableSource.DisplayFieldGuid.HasValue&&(!Id(p.TableSource.DisplayFieldGuid)||p.TableSource.DisplayFieldGuid==p.TableSource.FieldGuid))||
                    !ReportParameterLookupTypes.Supported(p.Type)||p.Cardinality!="single"||p.Presentation?.Control!="select")throw Denied();
            }
            else if(p.TableSource!=null)throw Denied();
            if(p.ValueSource=="query")
            {
                if(lookups==null||lookups.Count>=16||!ReportParameterQueryLookupShape.Valid(p.QuerySource)||
                    p.QuerySource!.Type!=p.Type||p.Cardinality!="single"||p.Presentation?.Control!="select"||
                    p.Dependencies?.Count>0)throw Denied();
            }
            else if(p.QuerySource!=null)throw Denied();
            ValidatePresentation(p);
            if((p.ValueSource=="manual")!=(p.Options.Count>0))throw Denied();
            var distinctOptions=new HashSet<object>();
            foreach(var option in p.Options)
                if(option==null||!Text(option.Label,256)||!distinctOptions.Add(Parse(p.Type,option.Value)))throw Denied();

            var resolved=new List<ReportParameterTarget>();
            foreach(var binding in p.Bindings)
            {
                var key=Normalize(binding);
                if(!map.TryGetValue(key,out var target)||target.System||!used.Add(key)||target.Type!=p.Type||
                    target.Cardinality!=p.Cardinality||target.Required&&!p.Required)throw Denied();
                resolved.Add(target);
            }
            // Validate every manual option and default, even if a different value is supplied at runtime.
            foreach(var option in p.Options)
                ValidateValue(p with{Cardinality="single"},new("value",new[]{option.Value}),resolved);
            if(p.Default!=null)ValidateValue(p,p.Default,resolved);
            var hasValue=values.Remove(p.Id,out var value);
            if(hasValue&&p.Presentation.Visibility!="visible")throw Denied();
            if(p.ValueSource=="organization")
            {
                if(organization==Guid.Empty)throw Denied();
                value=new("value",new[]{organization.ToString("D")});
            }
            else if(!hasValue)value=p.Default;
            if(value==null&&(p.Required||resolved.Any(t=>t.Required))&&!allowMissingForOptions)throw Denied();
            if(value!=null)ValidateValue(p,value,resolved);
            effective.Add(p.Id,(p.Type,value?.Mode=="value"&&p.Cardinality=="single"?value.Values[0]:null));
            if(p.ValueSource is "table" or "query")
            {
                if(resolved.Any(t=>t.Binding.Kind!="sql"))throw Denied();
                var requiredValues=new[]{p.Default,value}.Where(v=>v?.Mode=="value")
                    .Select(v=>v!.Values[0]).Distinct(StringComparer.Ordinal).ToArray();
                var conditions=(p.Dependencies??Array.Empty<ReportParameterDependency>()).Select(edge=>
                {
                    if(!effective.TryGetValue(edge.ParentParameterId,out var parent))throw Denied();
                    return new ParameterCascadeCondition(edge.MatchFieldGuid,parent.Type,parent.Value);
                }).ToArray();
                var queryInputs=(p.QueryBindings??Array.Empty<ReportParameterQueryBinding>()).Select(edge=>
                {
                    if(!effective.TryGetValue(edge.ParentParameterId,out var parent))throw Denied();
                    return new QueryLookupInput(edge.SqlParameter,parent.Type,parent.Value);
                }).ToArray();
                if(requiredValues.Length>0&&(conditions.Any(x=>x.Value==null)||queryInputs.Any(x=>x.Value==null)))throw Denied();
                lookups!.Add(new(p.TableSource,requiredValues,conditions,p.QuerySource,queryInputs.Length==0?null:queryInputs));
            }
            foreach(var target in resolved)
            {
                var b=target.Binding;
                if(b.Kind=="sql")
                {
                    if(!sql.TryGetValue(b.DatasetGuid,out var list))sql[b.DatasetGuid]=list=new(StringComparer.OrdinalIgnoreCase);
                    list.Add(b.SqlParameter!,value?.Mode=="value"?value.Values[0]:null);
                }
                else if(value?.Mode=="value")
                {
                    if(!filters.TryGetValue(b.DatasetGuid,out var list))filters[b.DatasetGuid]=list=new();
                    list.Add(new(b.FilterGuid!.Value,value.Values.ToList()));
                }
            }
        }
        if(values.Count!=0||map.Any(t=>!t.Value.System&&!used.Contains(t.Key)))throw Denied();
        return new(sql,filters);
    }
}
