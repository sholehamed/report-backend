using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record ReportParameterTableSource(Guid TableGuid,Guid FieldGuid,string Type,
    [property:System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    Guid? DisplayFieldGuid=null);
// Physical identifiers remain inside the server metadata boundary.
public sealed record LookupForeignKeyReference(string Schema,string Table,string Column);
public sealed record ReportParameterLookupSuggestion(ReportParameterTableSource Source,string SourceLabel,string ValueLabel);
public sealed record ReportParameterLookupPage(int Page,bool HasMore,IReadOnlyList<ReportParameterOption> Options);
public sealed record ResolvedParameterLookupCondition(Field Field,string Type,string? Value);
public sealed record ResolvedLookupBase(Table Registered,IReadOnlyCollection<Field> Allowed);
public sealed record ResolvedParameterTableSource(Table Registered,Field Field,IReadOnlyCollection<Field> Allowed,string CatalogName,string Type,Guid Organization,Field? DisplayField=null,IReadOnlyList<ResolvedParameterLookupCondition>? Conditions=null,
    Func<string,string,CancellationToken,Task<ResolvedLookupBase?>>? ResolveViewBase=null);

// Only server-resolved metadata crosses the infrastructure boundary.
public interface IReportParameterTableLookupVerifier
{
    Task<ReportParameterLookupPage> Options(ResolvedParameterTableSource source,int page,CancellationToken ct,string? search=null);
    Task<IReadOnlyList<LookupForeignKeyReference>> ForeignKeys(ResolvedParameterTableSource source,CancellationToken ct)
        =>Task.FromResult<IReadOnlyList<LookupForeignKeyReference>>(Array.Empty<LookupForeignKeyReference>());
    Task<bool> Contains(ResolvedParameterTableSource source,string value,CancellationToken ct);
    Task VerifyValues(ResolvedParameterTableSource source,IReadOnlyList<string> values,CancellationToken ct);
}

public static class ReportParameterLookupTypes
{
    public const int PageSize=50;
    public const int MaxPage=10000;
    public static bool DisplayCompatible(int sqlType,short maxLength)=>sqlType switch
    {
        167 or 175=>maxLength is >0 and <=256,
        231 or 239=>maxLength is >0 and <=512&&maxLength%2==0,
        _=>false
    };
    public static string? NormalizeSearch(string? search)
    {
        if(search==null)return null;
        if(search.Length>128||search.Contains('\0'))throw new ServiceExeption("عبارت جستجو معتبر نیست.");
        var trimmed=search.Trim();
        return trimmed.Length==0?null:trimmed;
    }
    public static bool Supported(string? type)=>type is "integer" or "identifier" or "date" or "boolean" or "decimal" or "datetime" or "text";
    public static bool Compatible(string type,int sqlType)=>type switch
    {
        "integer"=>sqlType is 48 or 52 or 56 or 127,
        "identifier"=>sqlType==36,
        "date"=>sqlType==40,
        "boolean"=>sqlType==104,
        "decimal"=>sqlType is 106 or 108,
        "datetime"=>sqlType==42,
        "text"=>sqlType is 167 or 231,
        _=>false
    };
    // All values of the physical column must fit the exact decimal(28,8) transport domain.
    public static bool CompatibleMetadata(string type,int sqlType,int precision,int scale,int maxLength=0)
        =>Compatible(type,sqlType)&&(type!="decimal"||precision is >=1 and <=28&&scale is >=0 and <=8&&scale<=precision&&precision-scale<=20)&&
            (type!="datetime"||scale is >=0 and <=7)&&
            (type!="text"||(sqlType==167?maxLength is >0 and <=256:maxLength is >0 and <=512&&maxLength%2==0));
}

// The catalog GUID is derived by the calling author/profile service from its saved parent,
// not accepted as a trusted runtime scope from a client. No public endpoint in this phase.
public sealed class ReportParameterTableLookup(IApplicationDbContext db,ReportFieldPolicy policy,
    ExternalService external,CustomQueryDraftStore store,IConfiguration configuration,IReportParameterTableLookupVerifier verifier)
{
    private static ServiceExeption Denied()=>new("منبع مقادیر پارامتر در دسترس نیست یا نوع آن معتبر نیست.");

    private async Task<ResolvedParameterTableSource> Resolve(Guid catalogGuid,ReportParameterTableSource source,CancellationToken ct,IReadOnlyList<ParameterCascadeCondition>? conditions=null)
    {
        if(!configuration.GetValue<bool>("Report:EnableParameterTableLookups")||
            !configuration.GetValue<bool>("Report:EnableReportParameterProfiles")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||
            catalogGuid==Guid.Empty||source==null||source.TableGuid==Guid.Empty||source.FieldGuid==Guid.Empty||
            (source.DisplayFieldGuid.HasValue&&(source.DisplayFieldGuid==Guid.Empty||source.DisplayFieldGuid==source.FieldGuid))||
            !ReportParameterLookupTypes.Supported(source.Type)||!await store.CanAuthor())throw Denied();
        var role=policy.Role;var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        var table=await db.Table.AsNoTracking().SingleOrDefaultAsync(t=>t.GUID==source.TableGuid&&t.SqlDatabaseGUID==catalogGuid&&!t.IsDelete,ct);
        if(table==null)throw Denied();
        var catalog=await db.SqlDatabase.AsNoTracking().SingleOrDefaultAsync(c=>c.GUID==catalogGuid&&!c.IsDelete,ct);
        if(catalog==null||string.IsNullOrWhiteSpace(catalog.EnName))throw Denied();
        var allowed=await policy.AllowedFields(role.Value).Where(f=>f.TableGUID==table.GUID).ToListAsync(ct);
        var field=allowed.SingleOrDefault(f=>f.GUID==source.FieldGuid);
        if(field==null)throw Denied();
        var display=source.DisplayFieldGuid.HasValue?allowed.SingleOrDefault(f=>f.GUID==source.DisplayFieldGuid.Value):null;
        if(source.DisplayFieldGuid.HasValue&&display==null)throw Denied();
        var filters=new List<ResolvedParameterLookupCondition>();
        if(conditions!=null&&conditions.Count>0)
        {
            if(!configuration.GetValue<bool>("Report:EnableParameterCascades")||conditions.Count>8)throw Denied();
            var seen=new HashSet<Guid>{field.GUID};
            if(display!=null)seen.Add(display.GUID);
            foreach(var condition in conditions)
            {
                if(condition==null||condition.FieldGuid==Guid.Empty||!seen.Add(condition.FieldGuid)||
                    !ReportParameterLookupTypes.Supported(condition.Type))throw Denied();
                var match=allowed.SingleOrDefault(f=>f.GUID==condition.FieldGuid)??throw Denied();
                if(condition.Value!=null)_=ReportParameterScalar.Parse(condition.Type,true,condition.Value);
                filters.Add(new(match,condition.Type,condition.Value));
            }
        }
        async Task<ResolvedLookupBase?> ResolveBase(string schema,string name,CancellationToken token)
        {
            var candidates=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==catalogGuid&&!t.IsDelete&&
                t.Schema==schema&&t.EnName==name).ToListAsync(token);
            var matches=candidates.Where(t=>t.Schema==schema&&t.EnName==name&&t.GUID!=table.GUID).ToArray();
            if(matches.Length!=1)return null;
            var baseTable=matches[0];
            var baseFields=await policy.AllowedFields(role.Value).Where(f=>f.TableGUID==baseTable.GUID).ToListAsync(token);
            return new(baseTable,baseFields);
        }
        return new(table,field,allowed,catalog.EnName,source.Type,org,display,filters,
            configuration.GetValue<bool>("Report:EnableParameterViewLookups")?ResolveBase:null);
    }

    // Suggestions are advisory and contain semantic identifiers only. No options or report rows are read.
    public async Task<IReadOnlyList<ReportParameterLookupSuggestion>> SuggestForeignKeys(Guid catalogGuid,ReportParameterTableSource origin,CancellationToken ct=default)
    {
        if(!configuration.GetValue<bool>("Report:EnableParameterFkSuggestions")||origin==null||
            origin.DisplayFieldGuid!=null||origin.Type is not ("integer" or "identifier"))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            var resolved=await Resolve(catalogGuid,origin,budget.Token);
            var references=await verifier.ForeignKeys(resolved,budget.Token);
            var role=policy.Role;
            var suggestions=new List<ReportParameterLookupSuggestion>();
            foreach(var reference in references.Distinct().Take(20))
            {
                budget.Token.ThrowIfCancellationRequested();
                var candidates=await db.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==catalogGuid&&!t.IsDelete&&
                    t.Schema==reference.Schema&&t.EnName==reference.Table).Take(2).ToListAsync(budget.Token);
                if(candidates.Count!=1||candidates[0].Schema!=reference.Schema||candidates[0].EnName!=reference.Table)continue;
                var table=candidates[0];
                var fields=await policy.AllowedFields(role).Where(f=>f.TableGUID==table.GUID&&f.EnName==reference.Column)
                    .Take(2).ToListAsync(budget.Token);
                if(fields.Count!=1||fields[0].EnName!=reference.Column)continue;
                var field=fields[0];var target=new ReportParameterTableSource(table.GUID,field.GUID,origin.Type);
                try
                {
                    var candidate=await Resolve(catalogGuid,target,budget.Token);
                    // Metadata-only verification checks physical type, restricted SQL access and both row policies.
                    await verifier.VerifyValues(candidate,Array.Empty<string>(),budget.Token);
                    suggestions.Add(new(target,SemanticLabels.Title(table.Name,table.EnName,"منبع مرتبط"),
                        SemanticLabels.Title(field.Name,field.EnName,"مقدار مرتبط")));
                }
                catch(ServiceExeption){/* An unavailable destination is not disclosed. */}
            }
            return suggestions.DistinctBy(x=>x.Source).OrderBy(x=>x.SourceLabel,StringComparer.Ordinal)
                .ThenBy(x=>x.Source.TableGuid).ThenBy(x=>x.Source.FieldGuid).ToArray();
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task<ReportParameterLookupPage> Options(Guid catalogGuid,ReportParameterTableSource source,int page=1,CancellationToken ct=default,string? search=null,IReadOnlyList<ParameterCascadeCondition>? conditions=null)
    {
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            return await verifier.Options(await Resolve(catalogGuid,source,budget.Token,conditions),page,budget.Token,search);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public async Task VerifyValues(Guid catalogGuid,ReportParameterTableSource source,IReadOnlyList<string> values,CancellationToken ct=default,IReadOnlyList<ParameterCascadeCondition>? conditions=null)
    {
        if(values==null||values.Count>2)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            var resolved=await Resolve(catalogGuid,source,budget.Token,conditions);
            foreach(var value in values)_=ReportParameterScalar.Parse(resolved.Type,true,value);
            await verifier.VerifyValues(resolved,values,budget.Token);
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // Membership is independent of the current option page. Never trust a client-supplied list.
    public async Task RequireValue(Guid catalogGuid,ReportParameterTableSource source,string value,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        try
        {
            budget.Token.ThrowIfCancellationRequested();
            var resolved=await Resolve(catalogGuid,source,budget.Token);
            _=ReportParameterScalar.Parse(resolved.Type,true,value);
            if(!await verifier.Contains(resolved,value,budget.Token))throw Denied();
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
