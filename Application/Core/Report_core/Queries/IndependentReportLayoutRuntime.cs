using System.Text;
using System.Text.Json;
using Application.Common.Exceptions;
using Application.Core.Permission_core;
using Application.Repository;
using Microsoft.Extensions.Configuration;

namespace Application.Core.Report_core.Queries;

// Only server-owned persisted layouts reach the renderer. The same logical values
// are used for authoring preflight, execution and final revision validation.
public sealed class IndependentReportLayoutRuntime(IndependentReportLayoutStore layouts,
    IndependentReportPreviewService previews,ReportFieldPolicy policy,ExternalService external,IConfiguration configuration)
{
    private static readonly JsonSerializerOptions Json=new(JsonSerializerDefaults.Web);
    private static ServiceExeption Denied()=>new("پیش‌نمایش طرح گزارش در دسترس نیست یا نسخه آن تغییر کرده است.");

    public async Task<IndependentLayoutPreview> Preview(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        CancellationToken ct=default)
        =>(await Execute(id,supplied,null,null,ct)).Preview;

    public async Task<IndependentSavedPivotPreview> PreviewSavedPivot(Guid id,Guid expectedRevision,Guid datasetGuid,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||expectedRevision==Guid.Empty||datasetGuid==Guid.Empty||supplied?.Count>100)throw Denied();
            var json=JsonSerializer.Serialize(supplied,Json);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json);
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
            async Task CheckScope()
            {
                if(!configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
                    !configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")||
                    !configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals")||
                    policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                token.ThrowIfCancellationRequested();
            }
            await CheckScope();
            var saved=await layouts.Open(id,inputs,token);
            if(saved==null||saved.ReportGuid!=id||saved.RevisionGuid!=expectedRevision)throw Denied();
            var definition=saved.Document.Pivots?.SingleOrDefault(p=>p.DatasetGuid==datasetGuid)??throw Denied();
            await CheckScope();
            var result=await previews.PreviewAdvancedPivot(id,definition,inputs,token);
            var response=new IndependentSavedPivotPreview(id,expectedRevision,result);
            if(result.DatasetGuid!=datasetGuid||
                Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(response,Json))>16_000_000)throw Denied();
            var refreshed=await layouts.Open(id,inputs,token);
            if(refreshed==null||refreshed.RevisionGuid!=expectedRevision||
                JsonSerializer.Serialize(refreshed,Json)!=JsonSerializer.Serialize(saved,Json))throw Denied();
            await CheckScope();
            return response;
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // Saved expressions are executed only from the server-owned revision. No caller
    // program, raw rows or bound SQL values are accepted by this method.
    internal async Task<IndependentSavedExpressionPreview> PreviewSavedExpressions(Guid id,Guid expectedRevision,
        Guid datasetGuid,string expressionScope,IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||expectedRevision==Guid.Empty||datasetGuid==Guid.Empty||
                expressionScope is not ("row" or "dataset")||supplied?.Count>100)throw Denied();
            var json=JsonSerializer.Serialize(supplied,Json);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json);
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
            async Task CheckScope(bool complete=false)
            {
                if(!configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
                    !configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions")||
                    (complete&&!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))||
                    policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                token.ThrowIfCancellationRequested();
            }
            await CheckScope();
            var saved=await layouts.Open(id,inputs,token);
            if(saved==null||saved.ReportGuid!=id||saved.RevisionGuid!=expectedRevision)throw Denied();
            var program=saved.Document.Expressions?.SingleOrDefault(p=>p.DatasetGuid==datasetGuid&&p.Scope==expressionScope)??throw Denied();
            var complete=program.Bindings.Any(b=>b.SourceKind=="aggregate");
            await CheckScope(complete);
            var result=await previews.PreviewExpressions(id,program,inputs,token);
            if(result.ReportGuid!=id||result.DatasetGuid!=datasetGuid||result.Scope!=expressionScope||
                (complete&&!result.Complete)||
                Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result,Json))>16_000_000)throw Denied();
            var refreshed=await layouts.Open(id,inputs,token);
            if(refreshed==null||refreshed.RevisionGuid!=expectedRevision||
                JsonSerializer.Serialize(refreshed,Json)!=JsonSerializer.Serialize(saved,Json))throw Denied();
            await CheckScope(complete);
            return new(id,expectedRevision,result);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }

    // Not exposed as an HTTP endpoint. Callers must pin the layout revision observed by the user.
    public async Task<IndependentExportSnapshot> CaptureExport(Guid id,Guid? expectedRevision,
        IReadOnlyList<ReportParameterInput>? supplied,CancellationToken ct=default)
    {
        var datasets=new List<IndependentExportDataset>();
        var (result,settings)=await Execute(id,supplied,datasets,expectedRevision,ct);
        return new(result.ReportGuid,result.Preview.Name,result.RevisionGuid,datasets.AsReadOnly()){PrintSettings=settings};
    }

    private async Task<(IndependentLayoutPreview Preview,IndependentPrintSettings? PrintSettings)> Execute(Guid id,IReadOnlyList<ReportParameterInput>? supplied,
        List<IndependentExportDataset>? export,Guid? expectedRevision,CancellationToken ct)
    {
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(25));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            if(id==Guid.Empty||supplied?.Count>100)throw Denied();
            var json=JsonSerializer.Serialize(supplied,Json);
            if(Encoding.UTF8.GetByteCount(json)>1_000_000)throw Denied();
            var inputs=JsonSerializer.Deserialize<ReportParameterInput[]>(json,Json);
            var role=policy.Role;
            var org=await external.GetCurrentOrgLocation();
            if(!role.HasValue||role.Value==Guid.Empty||org==Guid.Empty)throw Denied();
            async Task CheckScope(bool complete=false)
            {
                if(!configuration.GetValue<bool>("Report:EnableIndependentTableLayouts")||
                    (complete&&!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))||
                    (export!=null&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExport"))||
                    policy.Role!=role||await external.GetCurrentOrgLocation()!=org)throw Denied();
                token.ThrowIfCancellationRequested();
            }
            await CheckScope();
            var saved=await layouts.Open(id,inputs,token);
            if(export!=null&&saved?.RevisionGuid!=expectedRevision)throw Denied();
            var renderVisual=export==null&&saved?.Document.VisualLayout!=null&&
                configuration.GetValue<bool>("Report:EnableIndependentVisualLayout");
            var visualPivot=renderVisual&&saved!.Document.VisualLayout!.Blocks.Any(b=>b.Kind is "pivot" or "pivotChart");
            var visualExpressions=renderVisual&&saved!.Document.VisualLayout!.Blocks.Any(b=>b.Kind is "rowExpressions" or "datasetExpressions");
            var normalPivot=export==null&&!renderVisual&&saved?.Document.Pivots?.Count>0&&
                configuration.GetValue<bool>("Report:EnableIndependentPivotPreview");
            void CheckVisual()
            {
                if(saved?.Document.VisualLayout!=null&&export==null&&
                    renderVisual!=configuration.GetValue<bool>("Report:EnableIndependentVisualLayout"))throw Denied();
                if(visualPivot&&!configuration.GetValue<bool>("Report:EnableIndependentPivotPreview")||
                    visualExpressions&&!configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions")||
                    export==null&&!renderVisual&&saved?.Document.Pivots?.Count>0&&
                    normalPivot!=configuration.GetValue<bool>("Report:EnableIndependentPivotPreview"))throw Denied();
            }
            CheckVisual();
            var renderExpressions=configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions")&&
                saved?.Document.Expressions?.Count>0;
            var complete=export!=null||visualPivot||normalPivot||saved?.Document.Tables.Any(t=>t.Footer?.Scope is "dataset" or "group")==true||
                (renderExpressions&&saved!.Document.Expressions!.Any(p=>p.Bindings.Any(b=>b.SourceKind=="aggregate")));
            await CheckScope(complete);
            var result=export==null?await previews.PreviewSavedLayout(id,inputs,saved,renderVisual,token):
                await previews.ReadForExport(id,inputs,saved,export,token);
            // Bound the new response separately from the legacy preview. Complete rows
            // never leave the service, and excessive repeated group labels fail closed.
            if(Encoding.UTF8.GetByteCount(JsonSerializer.Serialize(result,Json))>16_000_000)throw Denied();
            var refreshed=await layouts.Open(id,inputs,token);
            if(result.ReportGuid!=id||result.RevisionGuid!=saved?.RevisionGuid||
                JsonSerializer.Serialize(refreshed,Json)!=JsonSerializer.Serialize(saved,Json))throw Denied();
            await CheckScope(complete);
            CheckVisual();
            if(normalPivot?result.Pivots?.Count!=saved!.Document.Pivots!.Count:result.Pivots!=null)throw Denied();
            if(renderVisual!=(result.VisualLayout!=null)||
                (renderVisual&&JsonSerializer.Serialize(result.VisualLayout,Json)!=JsonSerializer.Serialize(saved!.Document.VisualLayout,Json)))throw Denied();
            if(saved?.Document.Expressions?.Count>0&&
                (renderExpressions!=configuration.GetValue<bool>("Report:EnableIndependentLayoutExpressions")||
                 (renderExpressions?result.Expressions?.Count!=saved.Document.Expressions.Count:result.Expressions!=null)))throw Denied();
            return (result,saved?.Document.PrintSettings);
        }
        catch(JsonException){throw Denied();}
        catch(OperationCanceledException) when(!ct.IsCancellationRequested){throw Denied();}
    }
}

public sealed record IndependentSavedExpressionPreview(Guid ReportGuid,Guid RevisionGuid,IndependentExpressionPreview Result);
