using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentSavedLayout(Guid ReportGuid,Guid RevisionGuid,IndependentLayoutDocument Document);

// Internal authoring store; layout revisions do not mutate saved report sources or parameters.
public sealed class IndependentReportLayoutStore(IApplicationDbContext db,IndependentReportDesignStore reports,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration,
    IndependentReportFontPdfService? fontService=null)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private const int MaxBytes=1_000_000;
    private static ServiceExeption Denied()=>new("طرح جدول در دسترس نیست یا نسخه آن تغییر کرده است.");

    private async Task<(Guid Role,Guid Org)> Scope()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentTableLayouts"))throw Denied();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return (role.Value,org);
    }

    private static string Stamp(IndependentReportDesign row)
        =>Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(new{
            row.GUID,row.Name,row.OwnerRoleGuid,row.OrganizationGuid,row.CatalogGuid,
            row.IdentityJson,row.ParameterJson,row.SchemaJson},Json))));

    private static string Encode<T>(T value)
    {
        var json=JsonSerializer.Serialize(value,Json);
        if(Encoding.UTF8.GetByteCount(json)>MaxBytes)throw Denied();
        return json;
    }
    private static T Decode<T>(string json) where T:class
    {
        if(string.IsNullOrWhiteSpace(json)||Encoding.UTF8.GetByteCount(json)>MaxBytes)throw Denied();
        return JsonSerializer.Deserialize<T>(json,Json)??throw Denied();
    }

    private async Task<(IndependentReportDesignDto Report,string Stamp)> Verify(Guid id,
        IReadOnlyList<ReportParameterInput>? inputs,(Guid Role,Guid Org) scope,CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        var before=await reports.ReadDefinition(id,token);
        var stamp=Stamp(before.Row);
        if(before.Row.OwnerRoleGuid!=scope.Role||before.Row.OrganizationGuid!=scope.Org)throw Denied();
        var report=await reports.Open(id,inputs,token);
        await Recheck(id,stamp,scope,token);
        return (report,stamp);
    }
    private async Task Recheck(Guid id,string stamp,(Guid Role,Guid Org) scope,CancellationToken token)
    {
        var current=await reports.ReadDefinition(id,token);
        if(Stamp(current.Row)!=stamp||current.Row.OwnerRoleGuid!=scope.Role||current.Row.OrganizationGuid!=scope.Org||
            await Scope()!=scope)throw Denied();
        token.ThrowIfCancellationRequested();
    }

    private static IndependentSavedLayout ReadRow(IndependentReportLayout row,IndependentReportDesignDto report,string stamp)
    {
        if(row.ReportDesignGuid!=report.Guid||row.RevisionGuid==Guid.Empty||row.SourceStamp!=stamp)throw Denied();
        return new(report.Guid,row.RevisionGuid,IndependentReportLayoutContract.Freeze(report,Decode<IndependentLayoutDocument>(row.DocumentJson)));
    }
    private static IReadOnlyList<ReportParameterInput>? FreezeInputs(IReadOnlyList<ReportParameterInput>? supplied,out int bytes)
    {
        if(supplied?.Count>100)throw Denied();
        var json=Encode(supplied);bytes=Encoding.UTF8.GetByteCount(json);
        return supplied==null?null:Decode<ReportParameterInput[]>(json);
    }

    public async Task<IndependentSavedLayout?> Open(Guid id,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty)throw Denied();
            var scope=await Scope();var inputs=FreezeInputs(supplied,out _);
            var (report,stamp)=await Verify(id,inputs,scope,token);
            var row=await db.IndependentReportLayout.AsNoTracking().SingleOrDefaultAsync(r=>r.ReportDesignGuid==id,token);
            var result=row==null?null:ReadRow(row,report,stamp);
            await Recheck(id,stamp,scope,token);
            return result;
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public Task<IndependentSavedLayout> Save(Guid id,Guid? expectedRevision,IndependentLayoutDocument document,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        if(document==null)throw Denied();
        return SaveCore(id,expectedRevision,document,null,false,null,null,null,false,supplied,ct);
    }

    // Separate operation: table-only clients cannot erase or change print settings.
    // Passing null explicitly resets print settings to legacy defaults.
    public Task<IndependentSavedLayout> SavePrintSettings(Guid id,Guid? expectedRevision,
        IndependentPrintSettings? settings,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
        =>SaveCore(id,expectedRevision,null,settings,true,null,null,null,false,supplied,ct);

    public Task<IndependentSavedLayout> SavePivots(Guid id,Guid? expectedRevision,
        IReadOnlyList<ReportAdvancedPivotDefinition> pivots,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        if(pivots==null)throw Denied();
        return SaveCore(id,expectedRevision,null,null,false,pivots,null,null,false,supplied,ct);
    }

    // Separate revision-CAS operation: an empty list explicitly clears expressions.
    // Other edit paths preserve them even when the expression feature is disabled.
    internal Task<IndependentSavedLayout> SaveExpressions(Guid id,Guid? expectedRevision,
        IReadOnlyList<LayoutExpressionProgram> expressions,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        if(expressions==null)throw Denied();
        return SaveCore(id,expectedRevision,null,null,false,null,expressions,null,false,supplied,ct);
    }

    // Explicit null returns to Quick mode, without altering any other section.
    public Task<IndependentSavedLayout> SaveVisualLayout(Guid id,Guid? expectedRevision,
        IndependentVisualLayout? visual,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
        =>SaveCore(id,expectedRevision,null,null,false,null,null,visual,true,supplied,ct);

    private async Task<IndependentSavedLayout> SaveCore(Guid id,Guid? expectedRevision,IndependentLayoutDocument? document,
        IndependentPrintSettings? settings,bool printOnly,IReadOnlyList<ReportAdvancedPivotDefinition>? pivots,
        IReadOnlyList<LayoutExpressionProgram>? expressions,IndependentVisualLayout? visual,bool visualOnly,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||expectedRevision==Guid.Empty||
                (!visualOnly&&!printOnly&&pivots==null&&expressions==null&&(document==null||document.Tables==null||
                document.Tables.Count>IndependentDatasetContract.MaxDatasets))||
                (printOnly&&!configuration.GetValue<bool>("Report:EnableIndependentPrintSettings"))||
                (visualOnly&&!configuration.GetValue<bool>("Report:EnableIndependentVisualLayout"))||
                (pivots!=null&&(pivots.Count>IndependentDatasetContract.MaxDatasets||!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")))||
                (expressions!=null&&(expressions.Count>2*IndependentDatasetContract.MaxDatasets||!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))))throw Denied();
            var scope=await Scope();
            var inputs=FreezeInputs(supplied,out var inputBytes);
            var json=visualOnly?Encode(visual):expressions!=null?Encode(expressions):pivots!=null?Encode(pivots):printOnly?Encode(settings):Encode(document);
            if((long)inputBytes+Encoding.UTF8.GetByteCount(json)>MaxBytes)throw Denied();
            var (report,stamp)=await Verify(id,inputs,scope,token);
            var row=await db.IndependentReportLayout.AsNoTracking().SingleOrDefaultAsync(r=>r.ReportDesignGuid==id,token);
            if(row==null?expectedRevision.HasValue:expectedRevision!=row.RevisionGuid)throw Denied();
            var current=row==null?null:ReadRow(row,report,stamp).Document;
            IndependentLayoutDocument proposed;
            if(visualOnly)
            {
                proposed=(current??new IndependentLayoutDocument(IndependentReportLayoutContract.Version,
                    Array.Empty<IndependentTableDesign>())) with{VisualLayout=visual==null?null:Decode<IndependentVisualLayout>(json)};
            }
            else if(printOnly)
            {
                var chosen=settings==null?null:IndependentPrintSettingsContract.Resolve(Decode<IndependentPrintSettings>(json)).Settings;
                if(chosen?.Font is { } reference)
                {
                    if(fontService==null)throw Denied();
                    _=await fontService.ResolveAsync(reference,token);
                }
                proposed=(current??new IndependentLayoutDocument(IndependentReportLayoutContract.Version,
                    Array.Empty<IndependentTableDesign>())) with{PrintSettings=chosen};
            }
            else if(pivots!=null)
            {
                proposed=(current??new IndependentLayoutDocument(IndependentReportLayoutContract.Version,
                    Array.Empty<IndependentTableDesign>())) with{Pivots=Decode<ReportAdvancedPivotDefinition[]>(json)};
            }
            else if(expressions!=null)
            {
                proposed=(current??new IndependentLayoutDocument(IndependentReportLayoutContract.Version,
                    Array.Empty<IndependentTableDesign>())) with{Expressions=Decode<LayoutExpressionProgram[]>(json)};
            }
            else
            {
                proposed=Decode<IndependentLayoutDocument>(json);
                if(proposed.PrintSettings!=null&&proposed.PrintSettings!=current?.PrintSettings)throw Denied();
                if(proposed.Pivots!=null&&Encode(proposed.Pivots)!=Encode(current?.Pivots))throw Denied();
                if(proposed.Expressions!=null&&Encode(proposed.Expressions)!=Encode(current?.Expressions))throw Denied();
                if(proposed.VisualLayout!=null&&Encode(proposed.VisualLayout)!=Encode(current?.VisualLayout))throw Denied();
                proposed=proposed with{PrintSettings=current?.PrintSettings,Pivots=current?.Pivots,Expressions=current?.Expressions,VisualLayout=current?.VisualLayout};
            }
            var frozen=IndependentReportLayoutContract.Freeze(report,proposed);
            if(visualOnly)IndependentVisualLayoutContract.RequireSources(frozen);
            var canonical=Encode(frozen);
            if((long)inputBytes+Encoding.UTF8.GetByteCount(canonical)>MaxBytes)throw Denied();
            if(printOnly&&frozen.PrintSettings?.Font is { } finalFont)
            {
                if(fontService==null)throw Denied();
                await fontService.RequireReportFontAccess(finalFont,token);
            }
            await Recheck(id,stamp,scope,token);
            if(visualOnly&&!configuration.GetValue<bool>("Report:EnableIndependentVisualLayout"))throw Denied();
            if(printOnly&&!configuration.GetValue<bool>("Report:EnableIndependentPrintSettings"))throw Denied();
            if(pivots!=null&&!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview"))throw Denied();
            if(expressions!=null&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
            var revision=Guid.NewGuid();
            if(row==null)
            {
                var created=new IndependentReportLayout{ReportDesignGuid=id,RevisionGuid=revision,SourceStamp=stamp,
                    DocumentJson=canonical,Created=DateTime.UtcNow};
                db.IndependentReportLayout.Add(created);
                try{await db.SaveChangesAsync(token);}
                catch(DbUpdateException){throw Denied();}
                finally{db.IndependentReportLayout.Entry(created).State=EntityState.Detached;}
            }
            else
            {
                // EF includes the original revision and source stamp in the UPDATE predicate.
                // Attach only after authorization; detach on both success and conflict.
                db.IndependentReportLayout.Attach(row);
                try
                {
                    row.DocumentJson=canonical;row.RevisionGuid=revision;
                    await db.SaveChangesAsync(token);
                }
                catch(DbUpdateException){throw Denied();}
                finally{db.IndependentReportLayout.Entry(row).State=EntityState.Detached;}
            }
            return new(id,revision,frozen);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}
