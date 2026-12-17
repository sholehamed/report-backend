using System.Globalization;
using System.Numerics;
using Application.Common.Exceptions;
using static Application.Core.Report_core.Queries.ReportTableFooterContract;

namespace Application.Core.Report_core.Queries;

public sealed record LayoutExpressionBinding(Guid SymbolGuid,string SourceKind,TableLayoutField? Field=null,
    Guid? ParameterId=null,string? Operation=null);
public sealed record LayoutExpressionProgram(int ContractVersion,Guid DatasetGuid,string Scope,
    IReadOnlyList<LayoutExpressionBinding> Bindings,IReadOnlyList<LayoutExpressionDefinition> Definitions);
public sealed record LayoutExpressionBindingInfo(Guid SymbolGuid,string SourceKind,string ValueType,string Label);

// Internal bridge only. The caller must pass the freshly reopened authorized report,
// actual verified dataset rows and the output of the existing parameter/lookup binder.
// Neither a snapshot nor an authorized symbol catalog is a client request DTO.
internal static class ReportLayoutExpressionBindingContract
{
    private static ServiceExeption Denied()=>new("اتصال فرمول به منابع داده یا پارامترهای گزارش معتبر نیست.");
    internal static string? FieldType(TableLayoutField field)=>field.SqlType switch
    {
        48 or 52 or 56 or 127 when field.Scale==0=>"number",
        106 or 108 when field.Precision is >=1 and <=28&&field.Scale<=8&&field.Scale<=field.Precision=>"number",
        167 or 175 or 231 or 239=>"text",
        104=>"boolean",
        _=>null
    };
    internal static string? ParameterType(ReportParameterDefinition p)=>p.Cardinality=="single"&&
        p.Presentation?.Visibility is ("visible" or "readonly")&&p.ValueSource is ("free" or "manual" or "table" or "query")
        ?p.Type switch{"integer" or "decimal"=>"number","text"=>"text","boolean"=>"boolean",_=>null}:null;

    internal sealed record Bound(LayoutExpressionBinding Binding,LayoutExpressionBindingInfo Info,ReportParameterDefinition? Parameter);
    internal sealed class Plan
    {
        private readonly Guid reportGuid;
        private readonly IndependentDatasetSchema schema;
        private readonly Bound[] bindings;
        private readonly ReportLayoutExpressionContract.Plan expression;
        internal Plan(Guid reportGuid,IndependentDatasetSchema schema,LayoutExpressionProgram program,Bound[] bindings,
            ReportLayoutExpressionContract.Plan expression)
        {this.reportGuid=reportGuid;this.schema=schema;Program=program;this.bindings=bindings;this.expression=expression;}
        internal LayoutExpressionProgram Program{get;}
        internal IReadOnlyList<LayoutExpressionBindingInfo> Symbols=>Array.AsReadOnly(bindings.Select(b=>b.Info).ToArray());
        internal bool RequiresComplete=>bindings.Any(b=>b.Binding.SourceKind=="aggregate");

        internal IReadOnlyList<LayoutExpressionValue> Evaluate(Guid actualReport,IndependentDatasetSchema actualSchema,
            IReadOnlyList<IReadOnlyList<string?>> rows,bool complete,int? rowIndex,ReportParameterBindings bound,
            CancellationToken ct=default)
            =>Prepare(actualReport,actualSchema,rows,complete,bound,ct).Evaluate(rowIndex,ct);

        // A prepared snapshot is private to one authorized execution, not a shared cache.
        // Freeze row collections and bind parameters/aggregate fractions once, before rendering.
        internal Prepared Prepare(Guid actualReport,IndependentDatasetSchema actualSchema,
            IReadOnlyList<IReadOnlyList<string?>> rows,bool complete,ReportParameterBindings bound,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(actualReport!=reportGuid||actualSchema==null||actualSchema.DatasetGuid!=schema.DatasetGuid||
                actualSchema.Columns==null||!actualSchema.Columns.SequenceEqual(schema.Columns)||
                rows==null||rows.Count>MaxRows||(!complete&&rows.Count>MaxVisibleRows)||
                (RequiresComplete&&!complete)||bound==null||bound.SqlValues==null||bound.FilterValues==null||bound.FilterValues.Count!=0)throw Denied();
            var frozen=new List<IReadOnlyList<string?>>(rows.Count);
            foreach(var row in rows)
            {
                ct.ThrowIfCancellationRequested();
                if(row==null||row.Count!=schema.Columns.Count)throw Denied();
                frozen.Add(Array.AsReadOnly(row.ToArray()));
            }
            if(frozen.Count!=rows.Count)throw Denied();
            var scalar=new Dictionary<Guid,string?>();
            var exact=new Dictionary<Guid,(BigInteger N,BigInteger D)?>();
            foreach(var item in bindings)
            {
                ct.ThrowIfCancellationRequested();
                var b=item.Binding;
                if(b.SourceKind=="parameter")
                    scalar.Add(b.SymbolGuid,ReadParameter(item.Parameter!,bound));
                else if(b.SourceKind=="aggregate")
                    exact.Add(b.SymbolGuid,Aggregate(b,frozen,ct));
            }
            return new Prepared(Program.Scope,frozen.AsReadOnly(),bindings.Where(b=>b.Binding.SourceKind=="field").ToArray(),
                scalar,exact,expression);
        }
        // A replay is the same private verified raw spool, not a second SQL execution.
        // Aggregate state is bounded by the program, and rows are never materialized.
        internal async Task<long> RenderStreaming(ReportParameterBindings bound,long expectedRows,
            IndependentDatasetRead replay,Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            if(expectedRows<0||replay==null||sink==null||bound==null||bound.SqlValues==null||
                bound.FilterValues==null||bound.FilterValues.Count!=0)throw Denied();
            var scalar=new Dictionary<Guid,string?>();
            var accumulators=new Dictionary<Guid,AggregateAccumulator>();
            foreach(var item in bindings)
            {
                if(item.Binding.SourceKind=="parameter")scalar.Add(item.Binding.SymbolGuid,ReadParameter(item.Parameter!,bound));
                else if(item.Binding.SourceKind=="aggregate")accumulators.Add(item.Binding.SymbolGuid,new(item.Binding));
            }
            void Check(IReadOnlyList<string?> row,CancellationToken token)
            {
                ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
                if(row==null||row.Count!=schema.Columns.Count)throw Denied();
            }
            if(accumulators.Count>0)
            {
                long seen=0;
                var count=await replay((row,token)=>{
                    Check(row,token);seen=checked(seen+1);
                    if(seen>expectedRows)throw Denied();
                    foreach(var aggregate in accumulators.Values)aggregate.Add(row);
                    return ValueTask.CompletedTask;
                },ct);
                if(count!=expectedRows||seen!=expectedRows)throw Denied();
            }
            var exact=accumulators.ToDictionary(a=>a.Key,a=>a.Value.Complete(expectedRows));
            var fields=bindings.Where(b=>b.Binding.SourceKind=="field").ToArray();
            async ValueTask Emit(IReadOnlyList<string?>? row,CancellationToken token)
            {
                ct.ThrowIfCancellationRequested();token.ThrowIfCancellationRequested();
                var values=ValuesForRow(fields,scalar,row);
                var computed=expression.EvaluateExact(values,exact,token).ToDictionary(v=>v.CellGuid);
                await sink(Program.Definitions.Select(d=>computed[d.CellGuid].Value).ToArray(),token);
            }
            if(Program.Scope=="dataset")
            {
                await Emit(null,ct);
                return 1;
            }
            long emitted=0;
            var delivered=await replay(async(row,token)=>{
                Check(row,token);
                if(emitted>=expectedRows)throw Denied();
                await Emit(row,token);emitted=checked(emitted+1);
            },ct);
            if(delivered!=expectedRows||emitted!=expectedRows)throw Denied();
            return emitted;
        }
    }

    private static Dictionary<Guid,string?> ValuesForRow(Bound[] fields,Dictionary<Guid,string?> scalar,IReadOnlyList<string?>? row)
    {
        var values=new Dictionary<Guid,string?>(scalar);
        foreach(var item in fields)
        {
            var field=item.Binding.Field!;
            var raw=(row??throw Denied())[field.Ordinal-1];
            if(raw==null&&!field.Nullable)throw Denied();
            values.Add(item.Binding.SymbolGuid,FieldValue(field,item.Info.ValueType,raw));
        }
        return values;
    }

    internal sealed class Prepared
    {
        private readonly string scope;
        private readonly IReadOnlyList<IReadOnlyList<string?>> rows;
        private readonly Bound[] fields;
        private readonly Dictionary<Guid,string?> scalar;
        private readonly Dictionary<Guid,(BigInteger N,BigInteger D)?> exact;
        private readonly ReportLayoutExpressionContract.Plan expression;
        internal Prepared(string scope,IReadOnlyList<IReadOnlyList<string?>> rows,Bound[] fields,
            Dictionary<Guid,string?> scalar,Dictionary<Guid,(BigInteger N,BigInteger D)?> exact,
            ReportLayoutExpressionContract.Plan expression)
        {this.scope=scope;this.rows=rows;this.fields=fields;this.scalar=scalar;this.exact=exact;this.expression=expression;}

        internal IReadOnlyList<LayoutExpressionValue> Evaluate(int? rowIndex,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(scope=="row"?rowIndex==null||rowIndex.Value<0||rowIndex.Value>=rows.Count:rowIndex!=null)throw Denied();
            return expression.EvaluateExact(ValuesForRow(fields,scalar,rowIndex.HasValue?rows[rowIndex.Value]:null),exact,ct);
        }
    }

    internal static Plan Compile(IndependentReportDesignDto report,LayoutExpressionProgram requested,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(report==null||report.Guid==Guid.Empty||report.Identity?.Manifest?.Datasets==null||report.Identity.Routes==null||
            report.Schemas==null||report.Parameters?.Parameters==null||requested==null||requested.ContractVersion!=1||
            requested.DatasetGuid==Guid.Empty||requested.Scope is not ("row" or "dataset")||
            requested.Bindings==null||requested.Bindings.Count>ReportLayoutExpressionContract.MaxSymbols||requested.Definitions==null||
            report.Identity.Manifest.Datasets.Count(d=>d.DatasetGuid==requested.DatasetGuid)!=1)throw Denied();
        var schemas=report.Schemas.Where(s=>s.DatasetGuid==requested.DatasetGuid).ToArray();
        if(schemas.Length!=1||schemas[0].Columns==null||schemas[0].Columns.Count is <1 or >ReportTableLayoutContract.MaxColumns)throw Denied();
        var schema=new IndependentDatasetSchema(requested.DatasetGuid,Array.AsReadOnly(schemas[0].Columns.ToArray()));
        for(var i=0;i<schema.Columns.Count;i++)
            if(schema.Columns[i]==null||schema.Columns[i].Ordinal!=i+1||string.IsNullOrWhiteSpace(schema.Columns[i].Label))throw Denied();
        var symbols=new List<LayoutExpressionSymbol>();
        var bindings=new List<Bound>();
        var ids=new HashSet<Guid>();
        var unique=new HashSet<(string Kind,int? Ordinal,Guid? Parameter,string? Op)>();
        CustomQueryVerifiedColumn Field(TableLayoutField? field)
        {
            if(field==null||field.Ordinal<1||field.Ordinal>schema.Columns.Count||
                field!=TableLayoutField.From(schema.Columns[field.Ordinal-1]))throw Denied();
            return schema.Columns[field.Ordinal-1];
        }
        foreach(var b in requested.Bindings)
        {
            ct.ThrowIfCancellationRequested();
            if(b==null||b.SymbolGuid==Guid.Empty||!ids.Add(b.SymbolGuid)||
                !unique.Add((b.SourceKind,b.Field?.Ordinal,b.ParameterId,b.Operation)))throw Denied();
            string type,label;
            ReportParameterDefinition? parameter=null;
            switch(b.SourceKind)
            {
                case "field":
                    if(requested.Scope!="row"||b.ParameterId!=null||b.Operation!=null)throw Denied();
                    label=Field(b.Field).Label;type=FieldType(b.Field!)??throw Denied();
                    break;
                case "parameter":
                    if(b.Field!=null||b.Operation!=null||b.ParameterId==null||b.ParameterId==Guid.Empty)throw Denied();
                    var parameters=report.Parameters.Parameters.Where(p=>p.Id==b.ParameterId).ToArray();
                    if(parameters.Length!=1)throw Denied();
                    parameter=parameters[0];type=ParameterType(parameter)??throw Denied();
                    label=parameter.Presentation.Label;
                    if(parameter.Bindings==null||parameter.Bindings.Count is <1 or >32)throw Denied();
                    foreach(var p in parameter.Bindings)
                    {
                        if(p.Kind!="sql"||p.SqlParameter==null||!p.RevisionGuid.HasValue||
                            report.Identity.Routes.Count(r=>r.TargetInstanceGuid==p.DatasetGuid&&r.RevisionGuid==p.RevisionGuid.Value)!=1)throw Denied();
                    }
                    parameter=parameter with{Bindings=Array.AsReadOnly(parameter.Bindings.ToArray())};
                    break;
                case "aggregate":
                    if(b.ParameterId!=null||b.Operation is not ("countRows" or "count" or "sum" or "avg" or "min" or "max"))throw Denied();
                    type="number";
                    if(b.Operation=="countRows")
                    {
                        if(b.Field!=null)throw Denied();
                        label="تعداد سطرها";
                    }
                    else
                    {
                        label=Field(b.Field).Label;
                        if(b.Operation!="count")_=NumericScale(b.Field!);
                        label=(b.Operation switch{"count"=>"تعداد","sum"=>"جمع","avg"=>"میانگین","min"=>"کمینه",_=>"بیشینه"})+" "+label;
                    }
                    break;
                default:throw Denied();
            }
            symbols.Add(new(b.SymbolGuid,b.SourceKind,type));
            bindings.Add(new(b,new(b.SymbolGuid,b.SourceKind,type,label),parameter));
        }
        var plan=ReportLayoutExpressionContract.Compile(symbols,requested.Definitions,ct);
        var frozen=requested with{Bindings=Array.AsReadOnly(bindings.Select(b=>b.Binding).ToArray()),Definitions=plan.Definitions};
        return new Plan(report.Guid,schema,frozen,bindings.ToArray(),plan);
    }

    private static string? FieldValue(TableLayoutField field,string type,string? raw)
    {
        if(raw==null)return null;
        if(type=="number")
        {
            var scale=NumericScale(field);
            return Format(ParseUnits(raw,field,scale),scale);
        }
        if(type=="boolean")return raw switch{"0" or "false" or "False"=>"false","1" or "true" or "True"=>"true",_=>throw Denied()};
        return raw;
    }
    private static string? ReadParameter(ReportParameterDefinition p,ReportParameterBindings bound)
    {
        // Use the effective, already validated bound value, including defaults and
        // lookup membership. Never re-read raw supplied input or guess a default.
        string? value=null;
        var first=true;
        foreach(var b in p.Bindings)
        {
            if(!bound.SqlValues.TryGetValue(b.DatasetGuid,out var values)||values==null||
                !values.TryGetValue(b.SqlParameter!.ToUpperInvariant(),out var raw))throw Denied();
            if(!first&&!StringComparer.Ordinal.Equals(value,raw))throw Denied();
            first=false;value=raw;
        }
        if(value==null&&p.Required)throw Denied();
        var parsed=ReportParameterScalar.Parse(p.Type,p.Required,value).Value;
        return parsed switch
        {
            null=>null,
            string text=>text,
            long n=>n.ToString(CultureInfo.InvariantCulture),
            decimal n=>n.ToString("0.############################",CultureInfo.InvariantCulture),
            bool flag=>flag?"true":"false",
            _=>throw Denied()
        };
    }

    private static (BigInteger N,BigInteger D)? Aggregate(LayoutExpressionBinding binding,
        IReadOnlyList<IReadOnlyList<string?>> rows,CancellationToken ct)
    {
        var state=new AggregateAccumulator(binding);
        foreach(var row in rows){ct.ThrowIfCancellationRequested();state.Add(row);}
        return state.Complete(rows.Count);
    }

    private sealed class AggregateAccumulator
    {
        private readonly LayoutExpressionBinding binding;
        private readonly NumericStats? stats;
        private long count;
        internal AggregateAccumulator(LayoutExpressionBinding binding)
        {
            this.binding=binding;
            if(binding.Operation is not ("countRows" or "count"))stats=new(NumericScale(binding.Field!));
        }
        internal void Add(IReadOnlyList<string?> row)
        {
            if(binding.Operation=="countRows")return;
            var field=binding.Field!;
            if(row[field.Ordinal-1] is not string value){if(!field.Nullable)throw Denied();return;}
            if(binding.Operation=="count")count=checked(count+1);
            else stats!.Add(ParseUnits(value,field,stats.Scale));
        }
        internal (BigInteger N,BigInteger D)? Complete(long rows)
        {
            if(binding.Operation=="countRows")return (rows,BigInteger.One);
            if(binding.Operation=="count")return (count,BigInteger.One);
            var a=stats!;
            if(a.Count==0)return null;
            var divisor=Pow10(a.Scale);
            return binding.Operation switch
            {
                "sum"=>(a.Sum,divisor),
                "avg"=>(a.Sum,divisor*a.Count),
                "min"=>(a.Min,divisor),
                "max"=>(a.Max,divisor),
                _=>throw Denied()
            };
        }
    }
}
