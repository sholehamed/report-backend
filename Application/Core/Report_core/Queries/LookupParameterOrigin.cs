using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Application.Core.Report_core.Queries;

public sealed record LookupParameterOrigin(string Schema,string Table,string Column)
{
    // Advisory lineage only: no execution authorization and no inference from a parameter's name.
    public static LookupParameterOrigin? Find(CustomQueryDraft draft,string parameter)
    {
        if(!CustomQueryDraftAnalyzer.ValidParameterName(parameter))return null;
        var analysis=CustomQueryDraftAnalyzer.Analyze(draft);
        if(!analysis.StructurallyValid||analysis.OutputInspection?.Complete!=true||analysis.References.Count!=1)return null;
        var declaration=draft.Parameters.SingleOrDefault(p=>string.Equals(p.Name,parameter,StringComparison.OrdinalIgnoreCase));
        if(declaration==null||declaration.Source!="user"||declaration.Type is not ("integer" or "identifier"))return null;
        var parser=new TSql160Parser(true);
        var fragment=parser.Parse(new StringReader(draft.Sql),out var errors);
        if(errors.Count!=0||fragment is not TSqlScript script||script.Batches.Count!=1||
            script.Batches[0].Statements.Count!=1||script.Batches[0].Statements[0] is not SelectStatement select||
            select.WithCtesAndXmlNamespaces!=null||select.QueryExpression is not QuerySpecification query||
            query.FromClause?.TableReferences.Count!=1||query.FromClause.TableReferences[0] is not NamedTableReference table||
            table.Alias!=null||table.SchemaObject.Identifiers.Count!=2||query.WhereClause==null)return null;
        var schema=table.SchemaObject.SchemaIdentifier.Value;
        var name=table.SchemaObject.BaseIdentifier.Value;
        var occurrences=new ParameterOccurrences(parameter);
        select.Accept(occurrences);
        if(occurrences.Count!=1)return null;
        string? column=null;
        bool Walk(BooleanExpression expression)
        {
            if(expression is BooleanBinaryExpression binary&&binary.BinaryExpressionType==BooleanBinaryExpressionType.And)
                return Walk(binary.FirstExpression)&&Walk(binary.SecondExpression);
            if(expression is not BooleanComparisonExpression comparison||
                comparison.FirstExpression is not ColumnReferenceExpression field||field.MultiPartIdentifier?.Identifiers.Count!=1||
                comparison.SecondExpression is not VariableReference variable)return false;
            if(!string.Equals(variable.Name,parameter,StringComparison.OrdinalIgnoreCase))return true;
            if(comparison.ComparisonType!=BooleanComparisonType.Equals||column!=null)return false;
            column=field.MultiPartIdentifier.Identifiers[0].Value;
            return !string.IsNullOrWhiteSpace(column);
        }
        if(!Walk(query.WhereClause.SearchCondition)||column==null)return null;
        return new(schema,name,column);
    }

    private sealed class ParameterOccurrences(string parameter):TSqlFragmentVisitor
    {
        public int Count {get;private set;}
        public override void ExplicitVisit(VariableReference node)
        {
            if(string.Equals(node.Name,parameter,StringComparison.OrdinalIgnoreCase))Count++;
            base.ExplicitVisit(node);
        }
    }
}
