using System.Globalization;
using System.Numerics;
using System.Text;
using Application.Common.Exceptions;
using static Application.Core.Report_core.Queries.ReportTableFooterContract;

namespace Application.Core.Report_core.Queries;

// Private presentation engine. Symbols must be constructed from current authorized
// report metadata / bound inputs / aggregates; this is NOT an HTTP request contract.
public sealed record LayoutExpressionSymbol(Guid SymbolGuid,string SourceKind,string ValueType);
public sealed record LayoutExpression(string Kind,Guid? ReferenceGuid=null,string? LiteralType=null,string? Literal=null,
    LayoutExpression? Left=null,LayoutExpression? Right=null,LayoutExpression? Else=null);
// A semantic style, not client-supplied CSS. Conditions refer only to verified boolean result cells.
public sealed record LayoutConditionalFormat(Guid ConditionCellGuid,string Tone,bool WholeRow=false);
public sealed record LayoutExpressionDefinition(Guid CellGuid,string Label,string ValueType,LayoutExpression Expression)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public LayoutConditionalFormat? ConditionalFormat{get;init;}
}
public sealed record LayoutExpressionValue(Guid CellGuid,string ValueType,string? Value);

public static class ReportLayoutExpressionContract
{
    public const int MaxSymbols=256,MaxDefinitions=64,MaxNodes=512,MaxDepth=12,MaxTextLength=4096;
    private static ServiceExeption Denied()=>new("ساختار، نوع یا وابستگی فرمول طرح گزارش معتبر نیست.");
    private static bool ValidType(string? type)=>type is "number" or "text" or "boolean";

    // A compiled plan has no public constructor, mutable collections, code strings
    // or runtime callbacks. Reference IDs are checked before any value is read.
    public sealed class Plan
    {
        private readonly LayoutExpressionSymbol[] symbols;
        private readonly LayoutExpressionDefinition[] ordered;
        internal Plan(LayoutExpressionSymbol[] symbols,LayoutExpressionDefinition[] ordered)
        {this.symbols=symbols;this.ordered=ordered;}
        public IReadOnlyList<LayoutExpressionDefinition> Definitions=>Array.AsReadOnly(ordered);
        public IReadOnlyList<LayoutExpressionValue> Evaluate(IReadOnlyDictionary<Guid,string?> values,CancellationToken ct=default)
            =>EvaluateExact(values,new Dictionary<Guid,(BigInteger N,BigInteger D)?>(),ct);

        // Only the private binding engine supplies exact server-computed aggregates.
        internal IReadOnlyList<LayoutExpressionValue> EvaluateExact(IReadOnlyDictionary<Guid,string?> values,
            IReadOnlyDictionary<Guid,(BigInteger N,BigInteger D)?> exact,CancellationToken ct=default)
        {
            ct.ThrowIfCancellationRequested();
            if(values==null||exact==null||values.Count+exact.Count!=symbols.Length)throw Denied();
            var resolved=new Dictionary<Guid,Value>();
            foreach(var symbol in symbols)
            {
                ct.ThrowIfCancellationRequested();
                if(exact.TryGetValue(symbol.SymbolGuid,out var fraction))
                {
                    if(symbol.SourceKind!="aggregate"||symbol.ValueType!="number"||values.ContainsKey(symbol.SymbolGuid))throw Denied();
                    resolved.Add(symbol.SymbolGuid,fraction.HasValue?
                        new("number",Fraction.Make(fraction.Value.N,fraction.Value.D)):new("number"));
                }
                else
                {
                    if(!values.TryGetValue(symbol.SymbolGuid,out var raw))throw Denied();
                    resolved.Add(symbol.SymbolGuid,Parse(symbol.ValueType,raw));
                }
            }
            var output=new List<LayoutExpressionValue>(ordered.Length);
            foreach(var item in ordered)
            {
                ct.ThrowIfCancellationRequested();
                var result=Run(item.Expression,resolved,ct);
                if(result.Type!=item.ValueType)throw Denied();
                resolved.Add(item.CellGuid,result);
                output.Add(new(item.CellGuid,result.Type,FormatValue(result)));
            }
            return output.AsReadOnly();
        }
    }

    public static Plan Compile(IReadOnlyList<LayoutExpressionSymbol> authorizedSymbols,
        IReadOnlyList<LayoutExpressionDefinition> definitions,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(authorizedSymbols==null||definitions==null||authorizedSymbols.Count>MaxSymbols||
            definitions.Count is <1 or >MaxDefinitions)throw Denied();
        var symbols=authorizedSymbols.ToArray();
        var types=new Dictionary<Guid,string>();
        foreach(var symbol in symbols)
        {
            if(symbol==null||symbol.SymbolGuid==Guid.Empty||!ValidType(symbol.ValueType)||
                symbol.SourceKind is not ("field" or "parameter" or "aggregate" or "cell")||
                !types.TryAdd(symbol.SymbolGuid,symbol.ValueType))throw Denied();
        }
        var byId=new Dictionary<Guid,LayoutExpressionDefinition>();
        foreach(var definition in definitions)
        {
            if(definition==null||definition.CellGuid==Guid.Empty||!ValidType(definition.ValueType)||
                string.IsNullOrWhiteSpace(definition.Label)||definition.Label.Length>256||definition.Label.Any(char.IsControl)||
                !types.TryAdd(definition.CellGuid,definition.ValueType)||!byId.TryAdd(definition.CellGuid,definition))throw Denied();
        }
        var rowRules=0;
        foreach(var definition in definitions)
        {
            if(definition.ConditionalFormat is not { } format)continue;
            if(format.Tone is not ("positive" or "warning" or "negative" or "emphasis")||
                !byId.TryGetValue(format.ConditionCellGuid,out var condition)||condition.ValueType!="boolean"||
                (format.WholeRow&&++rowRules>1))throw Denied();
        }
        var state=new Dictionary<Guid,int>();
        var ordered=new List<LayoutExpressionDefinition>();
        var count=0;
        void CompileCell(Guid id)
        {
            ct.ThrowIfCancellationRequested();
            if(state.TryGetValue(id,out var status))
            {
                if(status==1)throw Denied(); // self and indirect cycles
                return;
            }
            state[id]=1;
            var item=byId[id];
            var (node,type)=Visit(item.Expression,1);
            if(type!=item.ValueType)throw Denied();
            ordered.Add(item with{Label=item.Label.Trim(),Expression=node});
            state[id]=2;
        }
        (LayoutExpression Node,string Type) Visit(LayoutExpression? node,int depth)
        {
            ct.ThrowIfCancellationRequested();
            if(node==null||depth>MaxDepth||++count>MaxNodes)throw Denied();
            if(node.Kind=="reference")
            {
                if(node.ReferenceGuid is not Guid id||!types.TryGetValue(id,out var type)||
                    node.LiteralType!=null||node.Literal!=null||node.Left!=null||node.Right!=null||node.Else!=null)throw Denied();
                if(byId.ContainsKey(id))CompileCell(id);
                return (node,type);
            }
            if(node.Kind=="literal")
            {
                if(node.ReferenceGuid!=null||!ValidType(node.LiteralType)||node.Left!=null||node.Right!=null||node.Else!=null)throw Denied();
                _=Parse(node.LiteralType!,node.Literal);
                return (node,node.LiteralType!);
            }
            if(node.ReferenceGuid!=null||node.LiteralType!=null||node.Literal!=null)throw Denied();
            var (left,a)=Visit(node.Left,depth+1);
            if(node.Kind=="not")
            {
                if(a!="boolean"||node.Right!=null||node.Else!=null)throw Denied();
                return (node with{Left=left},"boolean");
            }
            if(node.Kind is "upper" or "lower" or "trim" or "length" or "toText")
            {
                if((node.Kind!="toText"&&a!="text")||node.Right!=null||node.Else!=null)throw Denied();
                return (node with{Left=left},node.Kind=="length"?"number":"text");
            }
            var (right,b)=Visit(node.Right,depth+1);
            if(node.Kind is "replace" or "substring")
            {
                // Else is the third operand for these two functions, not a condition.
                var (third,c)=Visit(node.Else,depth+1);
                if(a!="text"||(node.Kind=="replace"?(b!="text"||c!="text"):(b!="number"||c!="number")))throw Denied();
                return (node with{Left=left,Right=right,Else=third},"text");
            }
            if(node.Kind is "formatNumber" or "formatPercent")
            {
                if(a!="number"||b!="number"||node.Else!=null)throw Denied();
                return (node with{Left=left,Right=right},"text");
            }
            if(node.Kind=="if")
            {
                var (otherwise,c)=Visit(node.Else,depth+1);
                if(a!="boolean"||b!=c)throw Denied();
                return (node with{Left=left,Right=right,Else=otherwise},b);
            }
            if(node.Else!=null||a!=b)throw Denied();
            var result=node.Kind switch
            {
                "add" or "subtract" or "multiply" or "divide" when a=="number"=>"number",
                "lt" or "lte" or "gt" or "gte" when a=="number"=>"boolean",
                "equal" or "notEqual"=>"boolean",
                "and" or "or" when a=="boolean"=>"boolean",
                "coalesce"=>a,
                "concat" when a=="text"=>"text",
                "contains" when a=="text"=>"boolean",
                _=>throw Denied()
            };
            return (node with{Left=left,Right=right},result);
        }
        foreach(var id in byId.Keys)CompileCell(id);
        return new Plan(symbols,ordered.ToArray());
    }

    private readonly record struct Fraction(BigInteger N,BigInteger D)
    {
        public static Fraction Make(BigInteger n,BigInteger d)
        {
            if(d.IsZero)throw Denied();
            if(d.Sign<0){n=-n;d=-d;}
            var gcd=BigInteger.GreatestCommonDivisor(BigInteger.Abs(n),d);
            n/=gcd;d/=gcd;
            if(n.GetBitLength()>4096||d.GetBitLength()>4096)throw Denied();
            return new(n,d);
        }
    }
    private sealed record Value(string Type,Fraction? Number=null,string? Text=null,bool? Boolean=null)
    {
        public bool IsNull=>Number==null&&Text==null&&Boolean==null;
    }
    private static Value Parse(string type,string? raw)
    {
        if(raw==null)return new(type);
        if(type=="text")
        {
            return TextValue(raw);
        }
        if(type=="boolean")return raw switch{"true"=>new(type,Boolean:true),"false"=>new(type,Boolean:false),_=>throw Denied()};
        if(type!="number"||raw.Length is <1 or >128)throw Denied();
        var negative=raw[0]=='-';var digits=negative?raw[1..]:raw;
        var dot=digits.IndexOf('.');
        var whole=dot<0?digits:digits[..dot];var fraction=dot<0?"":digits[(dot+1)..];
        if(whole.Length==0||(dot>=0&&fraction.Length==0)||fraction.Length>38||
            whole.Any(c=>c is <'0' or >'9')||fraction.Any(c=>c is <'0' or >'9'))throw Denied();
        var n=BigInteger.Parse(whole+fraction,CultureInfo.InvariantCulture);
        return new(type,Fraction.Make(negative?-n:n,Pow10(fraction.Length)));
    }

    private static string? FormatValue(Value value)
    {
        if(value.IsNull)return null;
        if(value.Type=="text")return value.Text;
        if(value.Type=="boolean")return value.Boolean==true?"true":"false";
        var n=value.Number!.Value;
        var formatted=Format(RoundRatio(n.N*Pow10(6),n.D),6);
        if(formatted.Length>128)throw Denied();
        return formatted;
    }

    private static Value Run(LayoutExpression node,IReadOnlyDictionary<Guid,Value> values,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
        if(node.Kind=="literal")return Parse(node.LiteralType!,node.Literal);
        if(node.Kind=="reference")return values[node.ReferenceGuid!.Value];
        var a=Run(node.Left!,values,ct);
        if(node.Kind=="not")return new("boolean",Boolean:a.Boolean.HasValue?!a.Boolean.Value:null);
        if(node.Kind=="if")
        {
            if(a.Boolean.HasValue)return Run(a.Boolean.Value?node.Right!:node.Else!,values,ct);
            // Infer the branch type from the already validated tree without reading values.
            return new(ResultType(node.Right!,values));
        }
        if(node.Kind=="coalesce")return a.IsNull?Run(node.Right!,values,ct):a;
        if(node.Kind is "upper" or "lower" or "trim" or "length" or "toText")
        {
            if(a.IsNull)return new(ResultType(node,values));
            return node.Kind switch
            {
                "upper"=>TextValue(a.Text!.ToUpperInvariant()),
                "lower"=>TextValue(a.Text!.ToLowerInvariant()),
                "trim"=>TextValue(a.Text!.Trim()),
                "length"=>new("number",Fraction.Make(ScalarOffsets(a.Text!).Length-1,BigInteger.One)),
                _=>TextValue(FormatValue(a)!)
            };
        }
        var b=Run(node.Right!,values,ct);
        if(node.Kind is "replace" or "substring")
        {
            var c=Run(node.Else!,values,ct);
            if(a.IsNull||b.IsNull||c.IsNull)return new("text");
            if(node.Kind=="replace")return TextValue(ReplaceBounded(a.Text!,b.Text!,c.Text!,ct));
            var offsets=ScalarOffsets(a.Text!);
            var start=Index(b,offsets.Length-1);
            var length=Index(c,offsets.Length-1-start);
            return TextValue(a.Text!.Substring(offsets[start],offsets[start+length]-offsets[start]));
        }
        var type=ResultType(node,values);
        // Explicit null propagation, including comparison and boolean operations.
        if(a.IsNull||b.IsNull)return new(type);
        if(node.Kind=="concat")return TextValue(a.Text!+b.Text!);
        if(node.Kind=="contains")return new("boolean",Boolean:a.Text!.Contains(b.Text!,StringComparison.Ordinal));
        if(node.Kind is "formatNumber" or "formatPercent")
            return TextValue(Fixed(a.Number!.Value,Index(b,6),node.Kind=="formatPercent"));
        if(node.Kind=="and")return new(type,Boolean:a.Boolean!.Value&&b.Boolean!.Value);
        if(node.Kind=="or")return new(type,Boolean:a.Boolean!.Value||b.Boolean!.Value);
        if(node.Kind is "equal" or "notEqual")
        {
            var equal=a.Type switch
            {
                "number"=>a.Number==b.Number,
                "text"=>StringComparer.Ordinal.Equals(a.Text,b.Text),
                "boolean"=>a.Boolean==b.Boolean,
                _=>throw Denied()
            };
            return new(type,Boolean:node.Kind=="equal"?equal:!equal);
        }
        var x=a.Number!.Value;var y=b.Number!.Value;
        if(node.Kind=="divide"&&y.N.IsZero)return new(type);
        if(node.Kind is "lt" or "lte" or "gt" or "gte")
        {
            var cmp=(x.N*y.D).CompareTo(y.N*x.D);
            return new(type,Boolean:node.Kind switch{"lt"=>cmp<0,"lte"=>cmp<=0,"gt"=>cmp>0,_=>cmp>=0});
        }
        var number=node.Kind switch
        {
            "add"=>Fraction.Make(x.N*y.D+y.N*x.D,x.D*y.D),
            "subtract"=>Fraction.Make(x.N*y.D-y.N*x.D,x.D*y.D),
            "multiply"=>Fraction.Make(x.N*y.N,x.D*y.D),
            "divide"=>Fraction.Make(x.N*y.D,x.D*y.N),
            _=>throw Denied()
        };
        return new(type,number);
    }
    // All lengths and substring indexes use Unicode scalar values (zero-based),
    // not UTF-16 halves or grapheme clusters. Invalid surrogate input is rejected.
    private static int[] ScalarOffsets(string text)
    {
        if(text.Length>MaxTextLength)throw Denied();
        var offsets=new List<int>(text.Length+1);
        for(var i=0;i<text.Length;i++)
        {
            offsets.Add(i);
            if(!char.IsSurrogate(text[i]))continue;
            if(!char.IsHighSurrogate(text[i])||i+1>=text.Length||!char.IsLowSurrogate(text[i+1]))throw Denied();
            i++;
        }
        offsets.Add(text.Length);
        return offsets.ToArray();
    }
    private static Value TextValue(string text)
    {
        _=ScalarOffsets(text);
        return new("text",Text:text);
    }
    private static int Index(Value value,int max)
    {
        var number=value.Number!.Value;
        if(number.D!=BigInteger.One||number.N<0||number.N>max)throw Denied();
        return (int)number.N;
    }
    private static string ReplaceBounded(string source,string oldValue,string newValue,CancellationToken ct)
    {
        if(oldValue.Length==0)throw Denied();
        var result=new StringBuilder(Math.Min(source.Length,MaxTextLength));
        var start=0;
        void Append(string value,int offset,int length)
        {
            if(length>MaxTextLength-result.Length)throw Denied();
            result.Append(value,offset,length);
        }
        while(true)
        {
            ct.ThrowIfCancellationRequested();
            var index=source.IndexOf(oldValue,start,StringComparison.Ordinal);
            if(index<0){Append(source,start,source.Length-start);return result.ToString();}
            Append(source,start,index-start);
            Append(newValue,0,newValue.Length);
            start=index+oldValue.Length;
        }
    }
    private static string Fixed(Fraction number,int digits,bool percent)
    {
        var scaled=RoundRatio(number.N*Pow10(digits+(percent?2:0)),number.D);
        var text=BigInteger.Abs(scaled).ToString(CultureInfo.InvariantCulture).PadLeft(digits+1,'0');
        if(digits>0)text=text[..^digits]+"."+text[^digits..];
        if(scaled.Sign<0)text="-"+text;
        if(text.Length>128)throw Denied();
        return percent?text+"%":text;
    }

    private static string ResultType(LayoutExpression node,IReadOnlyDictionary<Guid,Value> values)=>node.Kind switch
    {
        "literal"=>node.LiteralType!,
        "reference"=>values[node.ReferenceGuid!.Value].Type,
        "add" or "subtract" or "multiply" or "divide" or "length"=>"number",
        "upper" or "lower" or "trim" or "toText" or "concat" or "replace" or "substring" or "formatNumber" or "formatPercent"=>"text",
        "contains"=>"boolean",
        "equal" or "notEqual" or "lt" or "lte" or "gt" or "gte" or "not" or "and" or "or"=>"boolean",
        "if"=>ResultType(node.Right!,values),
        "coalesce"=>ResultType(node.Left!,values),
        _=>throw Denied()
    };
}
