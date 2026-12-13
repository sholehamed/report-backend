using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryParameter(string Name,string Label,string Type,bool Required,string Source);
public sealed record CustomQueryDraft(int ContractVersion,Guid CatalogGuid,string Title,string Sql,IReadOnlyList<CustomQueryParameter> Parameters,
    IReadOnlyList<CustomQueryOutputLabel>? OutputLabels=null);
public sealed record QueryDraftDiagnostic(string Code,int? Line=null,int? Column=null);
public sealed record QueryObjectReference(string? Schema,string Name);
public sealed record QueryDraftAnalysis(bool StructurallyValid,IReadOnlyList<QueryDraftDiagnostic> Diagnostics,
    IReadOnlyList<string> UsedParameters,IReadOnlyList<QueryObjectReference> References,CustomQueryOutputInspection? OutputInspection=null)
{
    // Intentionally not configurable or derived from the parse result.
    public bool ExecutionAllowed=>false;
}

public static class CustomQueryDraftAnalyzer
{
    private static readonly HashSet<string> Types=new(StringComparer.Ordinal)
        {"text","integer","decimal","boolean","date","datetime","identifier"};
    public const int MaxSqlLength=32000;
    public const int MaxParameters=100;

    public static bool ValidParameterName(string? name)
    {
        if(string.IsNullOrEmpty(name)||name.Length<2||name.Length>65||name[0]!='@')return false;
        static bool Letter(char c)=>c is >= 'a' and <= 'z' or >= 'A' and <= 'Z' or '_';
        return Letter(name[1])&&name.Skip(2).All(c=>Letter(c)||c is >= '0' and <= '9');
    }

    public static QueryDraftAnalysis Analyze(CustomQueryDraft? draft)
    {
        var diagnostics=new List<QueryDraftDiagnostic>();
        var declarations=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var visitor=new DraftVisitor(diagnostics);
        CustomQueryOutputInspection? inspection=null;
        QueryDraftAnalysis Result()=>new(diagnostics.Count==0,diagnostics.ToArray(),
            visitor.Variables.OrderBy(x=>x,StringComparer.OrdinalIgnoreCase).ToArray(),
            visitor.Objects.Distinct().ToArray(),inspection);
        if(draft==null){diagnostics.Add(new("draft_required"));return Result();}
        if(draft.ContractVersion!=1)diagnostics.Add(new("unsupported_version"));
        if(draft.CatalogGuid==Guid.Empty)diagnostics.Add(new("catalog_required"));
        if(string.IsNullOrWhiteSpace(draft.Title)||draft.Title.Trim().Length>256)diagnostics.Add(new("invalid_title"));
        if(draft.Parameters==null||draft.Parameters.Count>MaxParameters)
            diagnostics.Add(new("invalid_parameters"));
        else foreach(var parameter in draft.Parameters)
        {
            if(parameter==null||!ValidParameterName(parameter.Name)||
                string.IsNullOrWhiteSpace(parameter.Label)||parameter.Label.Trim().Length>256||
                parameter.Type==null||!Types.Contains(parameter.Type)||parameter.Source is not ("user" or "system"))
            {
                diagnostics.Add(new("invalid_parameter"));continue;
            }
            if(!declarations.Add(parameter.Name))diagnostics.Add(new("duplicate_parameter"));
        }
        if(string.IsNullOrWhiteSpace(draft.Sql)||draft.Sql.Length>MaxSqlLength)
        {diagnostics.Add(new("invalid_sql_length"));return Result();}

        var parser=new TSql160Parser(true);
        var fragment=parser.Parse(new StringReader(draft.Sql),out var errors);
        if(errors.Count>0)
        {
            foreach(var e in errors.Take(20))diagnostics.Add(new("sql_syntax",e.Line,e.Column));
            return Result();
        }
        if(fragment is not TSqlScript script||script.Batches.Count!=1||script.Batches[0].Statements.Count!=1||
           script.Batches[0].Statements[0] is not SelectStatement select)
        {diagnostics.Add(new("single_select_required"));return Result();}

        select.Accept(visitor);
        inspection=CustomQueryProjection.Inspect(select.QueryExpression);
        if(!CustomQueryProjection.ValidLabels(draft.OutputLabels,inspection))diagnostics.Add(new("invalid_output_labels"));
        foreach(var name in visitor.Variables)
            if(!declarations.Contains(name))diagnostics.Add(new("undeclared_parameter"));
        foreach(var name in declarations)
            if(!visitor.Variables.Contains(name))diagnostics.Add(new("unused_parameter"));
        return Result();
    }

    private sealed class DraftVisitor(List<QueryDraftDiagnostic> diagnostics):TSqlFragmentVisitor
    {
        public HashSet<string> Variables {get;}=new(StringComparer.OrdinalIgnoreCase);
        public List<QueryObjectReference> Objects {get;}=new();
        private void Reject(string code,TSqlFragment node)=>diagnostics.Add(new(code,node.StartLine,node.StartColumn));
        public override void ExplicitVisit(SelectStatement node)
        {
            if(node.Into!=null)Reject("select_into",node);
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(SelectSetVariable node)
        {Reject("variable_assignment",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(VariableReference node)
        {
            if(!ValidParameterName(node.Name))Reject("invalid_parameter_reference",node);
            else Variables.Add(node.Name);
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(GlobalVariableExpression node)
        {Reject("global_variable",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(NamedTableReference node)
        {
            var name=node.SchemaObject;
            if(name.Identifiers.Count>2)Reject("cross_catalog_reference",node);
            else if(name.BaseIdentifier.Value.StartsWith("#",StringComparison.Ordinal))Reject("temporary_source",node);
            else Objects.Add(new(name.SchemaIdentifier?.Value,name.BaseIdentifier.Value));
            base.ExplicitVisit(node);
        }
        public override void ExplicitVisit(OpenQueryTableReference node)
        {Reject("external_source",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(OpenRowsetTableReference node)
        {Reject("external_source",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(BulkOpenRowset node)
        {Reject("external_source",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(AdHocTableReference node)
        {Reject("external_source",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(VariableTableReference node)
        {Reject("variable_table_source",node);base.ExplicitVisit(node);}
        public override void ExplicitVisit(SchemaObjectFunctionTableReference node)
        {Reject("unresolved_table_function",node);base.ExplicitVisit(node);}
    }
}
