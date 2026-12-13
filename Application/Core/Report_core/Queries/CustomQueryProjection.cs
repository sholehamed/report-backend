using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Application.Core.Report_core.Queries;

public sealed record CustomQueryOutputLabel(int Ordinal,string Name,string Label);
public sealed record CustomQueryOutputColumn(int Ordinal,string Name,string TypeHint);
public sealed record CustomQueryOutputInspection(bool Complete,IReadOnlyList<CustomQueryOutputColumn> Columns,
    IReadOnlyList<QueryDraftDiagnostic> Diagnostics)
{
    public bool MetadataVerified=>false;
}

public static class CustomQueryProjection
{
    public const int MaxColumns=256;

    public static CustomQueryOutputInspection Inspect(QueryExpression expression)
    {
        var issues=new List<QueryDraftDiagnostic>();
        void Issue(string code,TSqlFragment node)=>issues.Add(new(code,node.StartLine,node.StartColumn));
        List<CustomQueryOutputColumn> Read(QueryExpression query,bool namesRequired)
        {
            if(query.ForClause!=null){Issue("output_non_tabular",query);return new();}
            if(query is QueryParenthesisExpression parens)return Read(parens.QueryExpression,namesRequired);
            if(query is BinaryQueryExpression binary)
            {
                var left=Read(binary.FirstQueryExpression,namesRequired);
                var right=Read(binary.SecondQueryExpression,false);
                if(left.Count!=right.Count)Issue("output_width_mismatch",binary);
                return left.Select(c=>c with{TypeHint="unknown"}).ToList();
            }
            if(query is not QuerySpecification specification){Issue("output_unresolved",query);return new();}
            if(specification.SelectElements.Count>MaxColumns){Issue("output_too_wide",query);return new();}
            var result=new List<CustomQueryOutputColumn>();
            var names=new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach(var element in specification.SelectElements)
            {
                if(element is not SelectScalarExpression scalar)
                {
                    Issue(element is SelectStarExpression?"output_wildcard":"output_unresolved",element);
                    continue;
                }
                var name=scalar.ColumnName?.Value;
                if(name==null&&scalar.Expression is ColumnReferenceExpression column)
                    name=column.MultiPartIdentifier?.Identifiers.LastOrDefault()?.Value;
                if(namesRequired)
                {
                    if(string.IsNullOrWhiteSpace(name)||name.Length>128)Issue("output_name_required",scalar);
                    else if(!names.Add(name))Issue("output_duplicate_name",scalar);
                }
                result.Add(new(result.Count+1,name??"",Hint(scalar.Expression)));
            }
            return result;
        }
        var columns=Read(expression,true);
        return new(issues.Count==0&&columns.Count>0,issues.Count==0?columns:Array.Empty<CustomQueryOutputColumn>(),issues);
    }

    private static string Hint(ScalarExpression expression)
    {
        if(expression is CastCall cast&&cast.DataType is SqlDataTypeReference type)
            return type.SqlDataTypeOption.ToString().ToLowerInvariant() switch
            {
                "int" or "bigint" or "smallint" or "tinyint" or "decimal" or "numeric" or "money" or "smallmoney" or "float" or "real"=>"number",
                "varchar" or "nvarchar" or "char" or "nchar" or "text" or "ntext"=>"text",
                "date" or "datetime" or "datetime2" or "smalldatetime" or "datetimeoffset" or "time"=>"date",
                "bit"=>"boolean","uniqueidentifier"=>"identifier",_=>"unknown"
            };
        return expression switch
        {
            IntegerLiteral or NumericLiteral or RealLiteral or MoneyLiteral=>"number",
            StringLiteral=>"text",_=>"unknown"
        };
    }

    public static bool ValidLabels(IReadOnlyList<CustomQueryOutputLabel>? labels,CustomQueryOutputInspection? inspection)
    {
        if(labels==null||labels.Count==0)return true;
        if(inspection?.Complete!=true||labels.Count>MaxColumns)return false;
        var seen=new HashSet<int>();
        return labels.All(l=>l!=null&&l.Ordinal>=1&&l.Ordinal<=inspection.Columns.Count&&seen.Add(l.Ordinal)&&
            string.Equals(l.Name,inspection.Columns[l.Ordinal-1].Name,StringComparison.Ordinal)&&
            !string.IsNullOrWhiteSpace(l.Label)&&l.Label.Trim().Length<=256&&l.Label.Length<=256);
    }
}
