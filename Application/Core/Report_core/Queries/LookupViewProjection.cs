using Application.Common.Exceptions;
using Microsoft.SqlServer.TransactSql.ScriptDom;

namespace Application.Core.Report_core.Queries;

public sealed record LookupViewProjection(string BaseSchema,string BaseName,IReadOnlyList<string> Columns)
{
    private static ServiceExeption Denied()=>new("ساختار یا دسترسی منبع مقادیر معتبر نیست.");

    // Deliberately narrow grammar. Only an unaliased, single-table, schema-bound projection
    // is equivalent to reading the registered base with its original mandatory row policies.
    public static LookupViewProjection Parse(string? definition,string schema,string view)
    {
        if(string.IsNullOrWhiteSpace(definition)||definition.Length>32768)throw Denied();
        var parser=new TSql160Parser(true);
        var stream=parser.GetTokenStream(new StringReader(definition),out var errors);
        if(errors.Count!=0)throw Denied();
        var tokens=stream.Where(t=>t.TokenType is not (TSqlTokenType.WhiteSpace or TSqlTokenType.SingleLineComment or TSqlTokenType.MultilineComment or TSqlTokenType.EndOfFile)).ToArray();
        var index=0;
        bool Take(string value)
        {
            if(index>=tokens.Length||!string.Equals(tokens[index].Text,value,StringComparison.OrdinalIgnoreCase))return false;
            index++;return true;
        }
        void Require(string value){if(!Take(value))throw Denied();}
        string Identifier()
        {
            if(index>=tokens.Length)throw Denied();
            var token=tokens[index++];var value=token.Text;
            if(token.TokenType==TSqlTokenType.Identifier&&value.Length is >0 and <=128)return value;
            if(value.Length>=2&&value[0]=='['&&value[^1]==']')
            {
                value=value[1..^1].Replace("]]","]");
                if(value.Length is >0 and <=128)return value;
            }
            throw Denied();
        }
        if(Take("CREATE")){if(Take("OR"))Require("ALTER");}
        else Require("ALTER");
        Require("VIEW");
        if(Identifier()!=schema)throw Denied();
        Require(".");
        if(Identifier()!=view)throw Denied();
        Require("WITH");Require("SCHEMABINDING");Require("AS");Require("SELECT");
        var columns=new List<string>();
        do
        {
            var name=Identifier();
            if(columns.Count>=64||columns.Contains(name,StringComparer.OrdinalIgnoreCase))throw Denied();
            columns.Add(name);
        }while(Take(","));
        Require("FROM");var baseSchema=Identifier();Require(".");var baseName=Identifier();
        Take(";");
        if(index!=tokens.Length||baseSchema==schema&&baseName==view)throw Denied();
        return new(baseSchema,baseName,columns);
    }
}
