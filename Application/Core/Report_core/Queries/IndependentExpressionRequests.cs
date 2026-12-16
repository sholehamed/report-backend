using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

public sealed record IndependentExpressionCatalogQuery(Guid ReportGuid,Guid DatasetGuid,string Scope,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentExpressionCatalog>,ISensitiveRequest;
public sealed record IndependentExpressionValidateQuery(Guid ReportGuid,[property:JsonRequired] LayoutExpressionProgram Program,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentExpressionValidation>,ISensitiveRequest;
public sealed record IndependentExpressionPreviewQuery(Guid ReportGuid,[property:JsonRequired] LayoutExpressionProgram Program,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentExpressionPreview>,ISensitiveRequest;
public sealed record IndependentExpressionSaveCommand(Guid ReportGuid,[property:JsonRequired] Guid? ExpectedRevisionGuid,
    [property:JsonRequired] IReadOnlyList<LayoutExpressionProgram> Expressions,
    IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentLayoutState>,ISensitiveRequest;
public sealed record IndependentSavedExpressionPreviewQuery(Guid ReportGuid,[property:JsonRequired] Guid ExpectedRevisionGuid,
    Guid DatasetGuid,string Scope,IReadOnlyList<ReportParameterInput>? Inputs=null):IRequest<IndependentSavedExpressionPreview>,ISensitiveRequest;

public sealed record ExpressionFieldOption(TableLayoutField Field,string Label,string? ValueType,IReadOnlyList<string> Aggregates);
public sealed record ExpressionParameterOption(Guid ParameterId,string Label,string ValueType);
public sealed record ExpressionFunctionOption(string Kind,IReadOnlyList<string> Operands,string ResultType);
public sealed record IndependentExpressionCatalog(Guid ReportGuid,Guid DatasetGuid,string Scope,
    IReadOnlyList<ExpressionFieldOption> Fields,IReadOnlyList<ExpressionParameterOption> Parameters,
    IReadOnlyList<string> DatasetAggregates,IReadOnlyList<ExpressionFunctionOption> Functions,
    int MaxSymbols,int MaxDefinitions,int MaxNodes,int MaxDepth,int MaxTextLength);
public sealed record IndependentExpressionValidation(Guid ReportGuid,LayoutExpressionProgram Program,
    IReadOnlyList<LayoutExpressionBindingInfo> Symbols,bool RequiresComplete);

// Catalog is derived from verified projected fields and already checked report parameters.
// No physical SQL name, bound value, permission assertion or raw row is returned.
internal static class IndependentExpressionCatalogContract
{
    internal static IndependentExpressionCatalog Build(IndependentReportDesignDto report,Guid dataset,string scope)
    {
        if(dataset==Guid.Empty||scope is not ("row" or "dataset")||
            report.Identity.Manifest.Datasets.Count(d=>d.DatasetGuid==dataset)!=1)
            throw new ServiceExeption("منبع فرمول معتبر نیست.");
        var schema=report.Schemas.SingleOrDefault(s=>s.DatasetGuid==dataset)??throw new ServiceExeption("منبع فرمول معتبر نیست.");
        var fields=schema.Columns.Select(column=>{
            var field=TableLayoutField.From(column);
            var type=ReportLayoutExpressionBindingContract.FieldType(field);
            return new ExpressionFieldOption(field,column.Label,scope=="row"?type:null,
                Array.AsReadOnly(type=="number"?new[]{"count","sum","avg","min","max"}:new[]{"count"}));
        }).ToArray();
        var parameters=report.Parameters.Parameters.Select(p=>(Parameter:p,Type:ReportLayoutExpressionBindingContract.ParameterType(p)))
            .Where(x=>x.Type!=null&&x.Parameter.Bindings.Count>0&&x.Parameter.Bindings.All(b=>b.Kind=="sql"&&b.SqlParameter!=null&&
                b.RevisionGuid.HasValue&&report.Identity.Routes.Count(r=>r.TargetInstanceGuid==b.DatasetGuid&&r.RevisionGuid==b.RevisionGuid.Value)==1))
            .Select(x=>new ExpressionParameterOption(x.Parameter.Id,x.Parameter.Presentation.Label,x.Type!)).ToArray();
        // "T" denotes the same concrete type for every occurrence in the signature.
        static ExpressionFunctionOption F(string kind,string result,params string[] operands)=>new(kind,Array.AsReadOnly(operands),result);
        var functions=new List<ExpressionFunctionOption>();
        foreach(var kind in new[]{"add","subtract","multiply","divide"})functions.Add(F(kind,"number","number","number"));
        foreach(var kind in new[]{"lt","lte","gt","gte"})functions.Add(F(kind,"boolean","number","number"));
        foreach(var kind in new[]{"equal","notEqual"})functions.Add(F(kind,"boolean","T","T"));
        foreach(var kind in new[]{"and","or"})functions.Add(F(kind,"boolean","boolean","boolean"));
        functions.Add(F("not","boolean","boolean"));
        functions.Add(F("if","T","boolean","T","T"));
        functions.Add(F("coalesce","T","T","T"));
        foreach(var kind in new[]{"upper","lower","trim"})functions.Add(F(kind,"text","text"));
        functions.Add(F("length","number","text"));
        functions.Add(F("concat","text","text","text"));
        functions.Add(F("contains","boolean","text","text"));
        functions.Add(F("replace","text","text","text","text"));
        functions.Add(F("substring","text","text","number","number"));
        functions.Add(F("toText","text","T"));
        functions.Add(F("formatNumber","text","number","number"));
        functions.Add(F("formatPercent","text","number","number"));
        return new(report.Guid,dataset,scope,Array.AsReadOnly(fields),Array.AsReadOnly(parameters),
            Array.AsReadOnly(new[]{"countRows"}),functions.AsReadOnly(),ReportLayoutExpressionContract.MaxSymbols,
            ReportLayoutExpressionContract.MaxDefinitions,ReportLayoutExpressionContract.MaxNodes,
            ReportLayoutExpressionContract.MaxDepth,ReportLayoutExpressionContract.MaxTextLength);
    }
}

public sealed class IndependentExpressionHandler(IndependentReportDesignStore reports,IndependentReportLayoutStore layouts,
    IndependentReportPreviewService previews,IndependentReportLayoutRuntime runtime,
    ReportFieldPolicy policy,ExternalService external,IConfiguration configuration):
    IRequestHandler<IndependentExpressionCatalogQuery,IndependentExpressionCatalog>,
    IRequestHandler<IndependentExpressionValidateQuery,IndependentExpressionValidation>,
    IRequestHandler<IndependentExpressionPreviewQuery,IndependentExpressionPreview>,
    IRequestHandler<IndependentExpressionSaveCommand,IndependentLayoutState>,
    IRequestHandler<IndependentSavedExpressionPreviewQuery,IndependentSavedExpressionPreview>
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("فرمول گزارش در دسترس نیست یا ساختار آن معتبر نیست.");
    private void RequireEnabled()
    {
        if(!configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
            !configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions"))throw Denied();
    }
    private async Task<(Guid Role,Guid Org)> Scope(CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();RequireEnabled();
        var role=policy.Role;
        var org=await external.GetCurrentOrgLocation();
        if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
        return (role.Value,org);
    }
    private async Task<T> Inspect<T>(Guid reportId,IReadOnlyList<ReportParameterInput>? inputs,
        Func<IndependentReportDesignDto,T> project,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            if(reportId==Guid.Empty||inputs?.Count>100)throw Denied();
            var scope=await Scope(token);
            var report=await reports.Open(reportId,inputs,token);
            var result=project(report);
            if(await Scope(token)!=scope)throw Denied();
            return result;
        }
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    public Task<IndependentExpressionCatalog> Handle(IndependentExpressionCatalogQuery r,CancellationToken ct)
        =>Inspect(r.ReportGuid,r.Inputs,report=>IndependentExpressionCatalogContract.Build(report,r.DatasetGuid,r.Scope),ct);

    public Task<IndependentExpressionValidation> Handle(IndependentExpressionValidateQuery r,CancellationToken ct)
    {
        RequireEnabled();
        if(r.Program==null)throw Denied();
        LayoutExpressionProgram program;
        try
        {
            var json=JsonSerializer.Serialize(r.Program,Json);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            program=JsonSerializer.Deserialize<LayoutExpressionProgram>(json,Json)??throw Denied();
        }
        catch(JsonException){throw Denied();}
        return Inspect(r.ReportGuid,r.Inputs,report=>{
            var plan=ReportLayoutExpressionBindingContract.Compile(report,program,ct);
            return new IndependentExpressionValidation(report.Guid,plan.Program,plan.Symbols,plan.RequiresComplete);
        },ct);
    }

    public async Task<IndependentExpressionPreview> Handle(IndependentExpressionPreviewQuery r,CancellationToken ct)
    {
        var scope=await Scope(ct);
        var result=await previews.PreviewExpressions(r.ReportGuid,r.Program,r.Inputs,ct);
        if(await Scope(ct)!=scope)throw Denied();
        return result;
    }
    public async Task<IndependentLayoutState> Handle(IndependentExpressionSaveCommand r,CancellationToken ct)
    {
        RequireEnabled();
        var saved=await layouts.SaveExpressions(r.ReportGuid,r.ExpectedRevisionGuid,r.Expressions,r.Inputs,ct);
        return new(saved.ReportGuid,saved.RevisionGuid,saved.Document);
    }
    public Task<IndependentSavedExpressionPreview> Handle(IndependentSavedExpressionPreviewQuery r,CancellationToken ct)
        =>runtime.PreviewSavedExpressions(r.ReportGuid,r.ExpectedRevisionGuid,r.DatasetGuid,r.Scope,r.Inputs,ct);
}
