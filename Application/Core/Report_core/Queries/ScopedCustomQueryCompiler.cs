using System.Data;
using Application.Common.Exceptions;
using Dapper;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Application.Core.Report_core.Queries;

public sealed record ScopedQueryOutput(int Ordinal,string Name,string Label,int SqlType);
public sealed record ScopedQueryPlan(string Sql,DynamicParameters Parameters,IReadOnlyList<ScopedQueryOutput> Outputs,string ParameterDeclarations);

// Internal compiler; callers must resolve catalog, source, field grants and organization on the server.
// Never forwards the author's SQL or executes a connection.
public static class ScopedCustomQueryCompiler
{
    private static ServiceExeption Denied()=>new("ساختار یا دسترسی کوئری برای اجرای محدود معتبر نیست.");
    public static ScopedQueryPlan Compile(CustomQueryDraft draft,Table registered,SqlSourceInfo physical,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,int? compositionSlot=null)
        =>CompileCore(draft,registered,physical,allowed,organization,values,compositionSlot,null);

    // Only the metadata verifier may supply a proven projection. SQL is still rebuilt from
    // authorized columns, and the equivalent physical table is the actual execution source.
    public static ScopedQueryPlan CompileProjectionView(CustomQueryDraft draft,Table registered,SqlSourceInfo view,
        IReadOnlyCollection<Field> allowed,Table baseRegistered,SqlSourceInfo basePhysical,IReadOnlyCollection<Field> baseAllowed,
        Guid organization,IReadOnlyDictionary<string,string?> values)
    {
        if(view.ObjectType!="View"||basePhysical.ObjectType!="Table"||baseRegistered.IsDelete||
            baseRegistered.GUID==Guid.Empty||baseRegistered.GUID==registered.GUID||
            baseRegistered.SqlDatabaseGUID!=registered.SqlDatabaseGUID||
            basePhysical.Schema!=baseRegistered.Schema||basePhysical.Name!=baseRegistered.EnName||
            view.Columns.Count is <1 or >64||
            view.Columns.Select(c=>c.ColumnName).Distinct(StringComparer.OrdinalIgnoreCase).Count()!=view.Columns.Count||
            view.Columns.Any(c=>!basePhysical.Columns.Any(b=>ReferenceEquals(b,c))))throw Denied();
        var viewScope=SqlSourceMetadata.ResolveFilters(view,registered);
        var baseScope=SqlSourceMetadata.ResolveFilters(basePhysical,baseRegistered);
        if(!viewScope.HasRequiredFilters(registered)||!baseScope.HasRequiredFilters(baseRegistered)||
            viewScope.Organization?.ColumnName!=baseScope.Organization?.ColumnName||
            viewScope.Deleted?.ColumnName!=baseScope.Deleted?.ColumnName)throw Denied();
        var intersection=allowed.Where(f=>baseAllowed.Count(b=>!b.IsDelete&&b.TableGUID==baseRegistered.GUID&&b.EnName==f.EnName)==1).ToArray();
        return CompileCore(draft,registered,view,intersection,organization,values,null,basePhysical);
    }

    private static ScopedQueryPlan CompileCore(CustomQueryDraft draft,Table registered,SqlSourceInfo physical,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,int? compositionSlot,
        SqlSourceInfo? projectionBase)
    {
        if(compositionSlot.HasValue&&compositionSlot.Value is not (0 or 1))throw Denied();
        if(draft==null||registered==null||physical==null||allowed==null||values==null||organization==Guid.Empty||
            registered.IsDelete||registered.GUID==Guid.Empty||registered.SqlDatabaseGUID!=draft.CatalogGuid||
            physical.ObjectType!=(projectionBase==null?"Table":"View")||physical.Schema!=registered.Schema||physical.Name!=registered.EnName)
            throw Denied();
        var analysis=CustomQueryDraftAnalyzer.Analyze(draft);
        if(!analysis.StructurallyValid||analysis.OutputInspection?.Complete!=true)throw Denied();
        // Respect explicit source-level opt-outs; auto/active missing columns fail closed.
        var filters=SqlSourceMetadata.ResolveFilters(physical,registered);
        if(!filters.HasRequiredFilters(registered))throw Denied();

        var parser=new TSql160Parser(true);
        var tokens=parser.GetTokenStream(new StringReader(draft.Sql),out var errors);
        if(errors.Count!=0)throw Denied();
        var cursor=new Cursor(tokens.Where(t=>t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment or TSqlTokenType.EndOfFile)).ToArray());
        var grants=allowed.Where(f=>!f.IsDelete&&f.TableGUID==registered.GUID).ToArray();
        SourceColumn Column(string name)
        {
            if(grants.Count(f=>f.EnName==name)!=1)throw Denied();
            var matches=physical.Columns.Where(c=>c.ColumnName==name).ToArray();
            if(matches.Length!=1||ReportFilterSql.Type(matches[0].SystemTypeId)=="other")throw Denied();
            return matches[0];
        }
        static string Col(SourceColumn c)=>"[q]."+SqlSourceMetadata.Quote(c.ColumnName);
        cursor.Require("SELECT");
        var outputs=new List<ScopedQueryOutput>();
        var projected=new List<string>();
        var nonAggregated=new HashSet<string>(StringComparer.Ordinal);
        var hasCount=false;
        do
        {
            var count=cursor.Peek("COUNT");
            if(count)cursor.Require("COUNT");
            // COUNT is only accepted as a function in this subset, not an unquoted column name.
            if(count)cursor.Require("(");
            var col=Column(cursor.Identifier());
            if(count){cursor.Require(")");cursor.Require("AS");hasCount=true;}
            var name=count?cursor.Identifier():cursor.Take("AS")?cursor.Identifier():col.ColumnName;
            if(!count)nonAggregated.Add(col.ColumnName);
            var ordinal=outputs.Count+1;
            var expected=analysis.OutputInspection.Columns.ElementAtOrDefault(ordinal-1);
            if(expected==null||expected.Name!=name)throw Denied();
            var label=draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==ordinal)?.Label??name;
            outputs.Add(new(ordinal,name,label,count?56:col.SystemTypeId));
            projected.Add((count?"COUNT("+Col(col)+")":Col(col))+" AS "+SqlSourceMetadata.Quote(name));
        }while(cursor.Take(","));
        if(outputs.Count!=analysis.OutputInspection.Columns.Count)throw Denied();
        cursor.Require("FROM");
        if(cursor.Identifier()!=registered.Schema)throw Denied();
        cursor.Require(".");
        if(cursor.Identifier()!=registered.EnName)throw Denied();

        var args=new DynamicParameters();
        var orgParameter=compositionSlot.HasValue?"source"+compositionSlot.Value+"Org":"CurrentOrgLocationGUID";
        var parameterDeclarations=new List<string>();
        if(filters.RequiresOrgLocation)
        {
            args.Add(orgParameter,organization,DbType.Guid);
            parameterDeclarations.Add("@"+orgParameter+" uniqueidentifier");
        }
        var conditions=filters.Predicates("q",compositionSlot).ToList();
        var declarations=draft.Parameters.ToDictionary(p=>p.Name,StringComparer.OrdinalIgnoreCase);
        var input=new Dictionary<string,string?>(StringComparer.OrdinalIgnoreCase);
        foreach(var v in values)
            if(v.Key==null||!input.TryAdd(v.Key,v.Value)||!declarations.TryGetValue(v.Key,out var d)||d.Source!="user")throw Denied();
        var bound=new Dictionary<string,(string Name,string Type)>(StringComparer.OrdinalIgnoreCase);
        void ReadComparison()
        {
            var col=Column(cursor.Identifier());
            var op=cursor.Operator();
            var parameter=cursor.Parameter();
            if(!declarations.TryGetValue(parameter,out var definition)||!Compatible(col.SystemTypeId,definition.Type))throw Denied();
            if(!bound.TryGetValue(parameter,out var binding))
            {
                var name=compositionSlot.HasValue?"source"+compositionSlot.Value+"Param"+bound.Count:"queryParam"+bound.Count;
                var value=input.GetValueOrDefault(parameter);
                if(definition.Source=="system")
                {
                    if(!parameter.Equals("@CurrentOrgLocationGUID",StringComparison.OrdinalIgnoreCase)||definition.Type!="identifier")throw Denied();
                    value=organization.ToString("D");
                }
                else if(parameter.Equals("@CurrentOrgLocationGUID",StringComparison.OrdinalIgnoreCase))throw Denied();
                Bind(args,name,definition,value);
                parameterDeclarations.Add("@"+name+" "+ParameterSqlType(definition.Type));
                binding=(name,definition.Type);bound.Add(parameter,binding);
            }
            conditions.Add(Col(col)+" "+op+" @"+binding.Name);
        }
        // Parentheses group boolean predicates, not identifiers. AND-only groups
        // can be flattened into the verified list without changing their meaning.
        void ReadConjunction(int depth)
        {
            do
            {
                if(cursor.Take("("))
                {
                    if(depth>=32)throw Denied();
                    ReadConjunction(depth+1);
                    cursor.Require(")");
                }
                else ReadComparison();
            }while(cursor.Take("AND"));
        }
        if(cursor.Take("WHERE"))ReadConjunction(0);
        if(bound.Count!=declarations.Count)throw Denied();
        var grouping=new List<SourceColumn>();
        if(cursor.Take("GROUP"))
        {
            cursor.Require("BY");
            do{grouping.Add(Column(cursor.Identifier()));}while(cursor.Take(","));
            if(grouping.Select(c=>c.ColumnName).Distinct(StringComparer.Ordinal).Count()!=grouping.Count)throw Denied();
        }
        cursor.Take(";");
        if(!cursor.End)throw Denied();
        if(hasCount||grouping.Count>0)
            if(!nonAggregated.IsSubsetOf(grouping.Select(c=>c.ColumnName)))throw Denied();
        var executionSource=projectionBase??physical;
        var sql="SELECT "+string.Join(", ",projected)+" FROM "+SqlSourceMetadata.Quote(executionSource.Schema)+"."+SqlSourceMetadata.Quote(executionSource.Name)+
            " AS [q]";
        if(conditions.Count>0)sql+=" WHERE "+string.Join(" AND ",conditions.Select(c=>"("+c+")"));
        if(grouping.Count>0)sql+=" GROUP BY "+string.Join(", ",grouping.Select(Col));
        return new(sql,args,outputs,string.Join(", ",parameterDeclarations));
    }

    private static string ParameterSqlType(string type)=>type switch
    {
        "text"=>"nvarchar(4000)","integer"=>"bigint","decimal"=>"decimal(28,8)",
        "boolean"=>"bit","identifier"=>"uniqueidentifier","date"=>"date","datetime"=>"datetime2(7)",
        _=>throw Denied()
    };

    private static bool Compatible(int sqlType,string type)=>type switch
    {
        "integer"=>sqlType is 48 or 52 or 56 or 127,
        "decimal"=>sqlType is 48 or 52 or 56 or 127 or 106 or 108 or 60 or 122,
        "text"=>sqlType is 167 or 175 or 231 or 239,
        "boolean"=>sqlType==104,"identifier"=>sqlType==36,
        "date"=>sqlType==40,"datetime"=>sqlType is 42 or 58 or 61,_=>false
    };
    private static void Bind(DynamicParameters args,string name,CustomQueryParameter definition,string? value)
    {
        var (parsed,type)=ReportParameterScalar.Parse(definition.Type,definition.Required,value);
        args.Add(name,parsed,type,size:type==DbType.String?4000:null,precision:type==DbType.Decimal?(byte)28:null,scale:type==DbType.Decimal?(byte)8:type==DbType.DateTime2?(byte)7:null);
    }

    // Grammar consumes every non-comment token. Unknown syntax is not silently discarded.
    private sealed class Cursor(TSqlParserToken[] tokens)
    {
        private int index;
        public bool End=>index==tokens.Length;
        public bool Peek(string text)=>!End&&string.Equals(tokens[index].Text,text,StringComparison.OrdinalIgnoreCase);
        public bool Take(string text){if(!Peek(text))return false;index++;return true;}
        public void Require(string text){if(!Take(text))throw Denied();}
        public string Identifier()
        {
            if(End)throw Denied();
            var token=tokens[index++];
            var text=token.Text;
            if(token.TokenType==TSqlTokenType.Identifier&&text.Length is >0 and <=128)return text;
            if(text.Length>=2&&text[0]=='['&&text[^1]==']')
            {
                var decoded=text[1..^1].Replace("]]","]");
                if(decoded.Length is >0 and <=128)return decoded;
            }
            throw Denied();
        }
        public string Parameter()
        {
            if(End)throw Denied();
            var token=tokens[index++];var text=token.Text;
            if(token.TokenType!=TSqlTokenType.Variable||!CustomQueryDraftAnalyzer.ValidParameterName(text))throw Denied();
            return text;
        }
        public string Operator()
        {
            foreach(var op in new[]{"<>","!=","<=",">=","="})
                if(Take(op))return op;
            if(Take("<")){if(Take("="))return "<=";if(Take(">"))return "<>";return "<";}
            if(Take(">")){if(Take("="))return ">=";return ">";}
            if(Take("!")){Require("=");return "!=";}
            throw Denied();
        }
    }
}
