using Application.Common.Models;
using Application.Core.Report_core.Commands.CreateReport;
using Application.Core.Report_core.Commands.UpdateReport;
using Application.Core.Report_core.Commands.DeleteReport;
using Application.Core.Report_core.Commands.ReportCreateFromDesigner;
using Application.Core.Report_core.Queries;
using Microsoft.AspNetCore.Http.HttpResults;
using NSwag.Annotations;

namespace Web.Endpoints;

public class Report : EndpointGroupBase
{
    public override void Map(WebApplication app)
    {
        var group=app.MapGroup(this);
        group
            //.RequireAuthorization()
            .MapGet(ReportFindAll, "FindAll")
            .MapPost(GetReportWithPagination, "BindPaging")
            .MapPost(CreateReport)
            .MapPost(CreateFromDesigner, "CreateFromDesigner")
            .MapPut(UpdateReport)
            .MapGet(GetReportById, "{Guid}")
            .MapGet(GetTableConfig, "GetTableConfig/{reportId}")
            .MapGet(GetQuery, "GetQuery/{Guid}")
            .MapGet(GetOutputDesign,"OutputDesign/{reportGuid:guid}")
            .MapPut(SaveOutputDesign,"OutputDesign")
            .MapGet(GetOutputColumns,"OutputColumns/{reportGuid:guid}")
            .MapGet(DesignerCatalogs,"Designer/Catalogs")
            .MapGet(ReportDesignerSources,"Designer/Sources/{catalogGuid:guid}")
            .MapGet(ReportDesignerSourceDescriptor,"Designer/SourceDescriptor/{sourceGuid:guid}")
            .MapGet(CustomQueryAccess,"Designer/CustomQueries/Access")
            .MapGet(CustomQueryList,"Designer/CustomQueries/Catalog/{catalogGuid:guid}")
            .MapPost(CustomQueryAnalyze,"Designer/CustomQueries/Analyze")
            .MapPost(CustomQueryPreview,"Designer/CustomQueries/Preview")
            .MapPost(QueryDesignList,"Designer/QueryReports/List")
            .MapPost(QueryDesignCreate,"Designer/QueryReports")
            .MapPost(QueryDesignRead,"Designer/QueryReports/Read")
            .MapPost(QueryDesignPreview,"Designer/QueryReports/Preview")
            .MapPost(CompositionInspect,"Designer/ComposedReports/Inspect")
            .MapPost(CompositionVerify,"Designer/ComposedReports/Verify")
            .MapPost(CompositionSample,"Designer/ComposedReports/Preview")
            .MapPost(ComposedCreate,"Designer/ComposedReports")
            .MapPost(ComposedList,"Designer/ComposedReports/List")
            .MapPost(ComposedOpen,"Designer/ComposedReports/Open")
            .MapPost(ComposedRead,"Designer/ComposedReports/Read")
            .MapPost(ComposedPreview,"Designer/ComposedReports/SavedPreview")
            .MapPost(ParameterProfileTargets,"Designer/ParameterProfiles/Targets")
            .MapPost(ParameterProfileValidate,"Designer/ParameterProfiles/Validate")
            .MapPost(ParameterProfileCreate,"Designer/ParameterProfiles")
            .MapPost(ParameterProfileList,"Designer/ParameterProfiles/List")
            .MapPost(ParameterProfileOpen,"Designer/ParameterProfiles/Open")
            .MapPost(ParameterProfilePreview,"Designer/ParameterProfiles/Preview")
            .MapPost(ParameterProfileOptions,"Designer/ParameterProfiles/Options")
            .MapPost(ParameterProfileFkSuggestions,"Designer/ParameterProfiles/FkSuggestions")
            .MapPost(ParameterProfileSavedOptions,"Designer/ParameterProfiles/SavedOptions")
            .MapPost(ParameterProfileDependentOptions,"Designer/ParameterProfiles/DependentOptions")
            .MapPost(ParameterProfileQueryOptions,"Designer/ParameterProfiles/QueryOptions")
            .MapPost(ParameterProfileQuerySourceColumns,"Designer/ParameterProfiles/QuerySourceColumns")
            .MapPost(ParameterProfileQuerySourceInputs,"Designer/ParameterProfiles/QuerySourceInputs")
            .MapPost(ParameterProfileBoundQuerySourceColumns,"Designer/ParameterProfiles/BoundQuerySourceColumns")
            .MapPost(CustomQueryCreate,"Designer/CustomQueries")
            .MapGet(CustomQueryRead,"Designer/CustomQueries/{queryGuid:guid}")
            .MapPut(CustomQuerySave,"Designer/CustomQueries")
            .MapGet(CustomQueryHistory,"Designer/CustomQueries/{queryGuid:guid}/History")
            .MapGet(DesignerGraph,"Designer/Output/{reportGuid:guid}")
            .MapGet(ReportDesignerRelationFields,"Designer/RelationFields/{reportGuid:guid}/{targetGuid:guid}")
            .MapPost(ReportDesignerRelationMutation,"Designer/Relations")
            .MapGet(ReportDesignerRelatedSelection,"Designer/RelatedSelection/{reportGuid:guid}/{joinGuid:guid}")
            .MapPut(ReportDesignerSaveRelatedSelection,"Designer/RelatedSelection")
            .MapGet(DesignerSettings,"Designer/Settings/{reportGuid:guid}")
            .MapPut(SaveDesignerSettings,"Designer/Settings")
            .MapPut(DesignerSave,"Designer/Output")
            .MapGet(DesignerPaths,"Designer/Paths/{reportGuid:guid}/{targetGuid:guid}")
            .MapGet(DesignerFilters,"Designer/Filters/{reportGuid:guid}")
            .MapPut(DesignerSaveFilters,"Designer/Filters")
            .MapPut(SaveOutputColumns,"OutputColumns")
            .MapPost(Preview,"Preview/{reportGuid:guid}")
            .MapPost(Export,"Export/{reportGuid:guid}/{format}")
            .MapPost(ExportPdfData,"ExportPdfData/{reportGuid:guid}")
            .MapGet(GetChartDesign,"ChartDesign/{reportGuid:guid}")
            .MapPut(SaveChartDesign,"ChartDesign")
            .MapGet(ReadCharts,"Charts/{reportGuid:guid}")
            .MapPost(ReadFilteredCharts,"Charts/{reportGuid:guid}")
            .MapGet(GetFilterDesign,"FilterDesign/{reportGuid:guid}")
            .MapPut(SaveFilterDesign,"FilterDesign")
            .MapGet(GetRuntimeFilters,"Filters/{reportGuid:guid}")
            .MapGet(GetLookupOptions,"Filters/{reportGuid:guid}/{filterGuid:guid}/Options")
            .MapPost(PreviewChart,"ChartPreview/{reportGuid:guid}")
            .MapPost(GetQueryResult, "GetQueryResult/{reportId}")
            .MapDelete(DeleteReport, "{Guid}")
            ;
        MapIndependent<IndependentDraftCaptureCommand,IndependentReportDraftDto>(group,"Draft/Capture",IndependentDraftCapture);
        MapIndependent<IndependentDraftReadQuery,IndependentReportDraftDto>(group,"Draft/Read",IndependentDraftRead);
        MapIndependent<IndependentDraftDiscardCommand,bool>(group,"Draft/Discard",IndependentDraftDiscard);
        MapIndependent<IndependentDraftValidateCommand,IndependentReportDraftValidation>(group,"Draft/Validate",IndependentDraftValidate);
        MapIndependent<IndependentDraftOptionsQuery,ReportParameterLookupPage>(group,"Draft/Options",IndependentDraftOptions);
        MapIndependent<IndependentDraftQuerySourceInputsQuery,QueryLookupInputCatalog>(group,"Draft/QuerySourceInputs",IndependentDraftQuerySourceInputs);
        MapIndependent<IndependentDraftQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>(group,"Draft/QuerySourceColumns",IndependentDraftQuerySourceColumns);
        MapIndependent<IndependentDraftBoundQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>(group,"Draft/BoundQuerySourceColumns",IndependentDraftBoundQuerySourceColumns);
        MapIndependent<IndependentReportCreateCommand,IndependentReportDraftSaved>(group,"Create",IndependentReportCreate);
        MapIndependent<IndependentReportListQuery,IndependentReportDesignPage>(group,"List",IndependentReportList);
        MapIndependent<IndependentReportDefinitionQuery,IndependentReportSavedDefinition>(group,"Definition",IndependentReportDefinition);
        MapIndependent<IndependentReportOptionsQuery,ReportParameterLookupPage>(group,"Options",IndependentReportOptions);
        MapIndependent<IndependentReportPreviewQuery,IndependentReportPreview>(group,"Preview",IndependentReportPreview);
        MapIndependent<IndependentPivotPreviewQuery,ReportPivotResult>(group,"Pivot/Preview",IndependentPivotPreview);
        MapIndependent<IndependentAdvancedPivotPreviewQuery,ReportAdvancedPivotResult>(group,"Pivot/AdvancedPreview",IndependentAdvancedPivotPreview);
        MapIndependent<IndependentPivotSaveCommand,IndependentLayoutState>(group,"Pivot/Save",IndependentPivotSave);
        MapIndependent<IndependentSavedPivotPreviewQuery,IndependentSavedPivotPreview>(group,"Pivot/SavedPreview",IndependentSavedPivotPreview);
        MapIndependent<IndependentExpressionCatalogQuery,IndependentExpressionCatalog>(group,"Expressions/Catalog",IndependentExpressionCatalog);
        MapIndependent<IndependentExpressionValidateQuery,IndependentExpressionValidation>(group,"Expressions/Validate",IndependentExpressionValidate);
        MapIndependent<IndependentExpressionPreviewQuery,IndependentExpressionPreview>(group,"Expressions/Preview",IndependentExpressionPreview);
        MapIndependent<IndependentExpressionSaveCommand,IndependentLayoutState>(group,"Expressions/Save",IndependentExpressionSave);
        MapIndependent<IndependentSavedExpressionPreviewQuery,IndependentSavedExpressionPreview>(group,"Expressions/SavedPreview",IndependentSavedExpressionPreview);
        MapIndependent<IndependentLayoutOpenQuery,IndependentLayoutState>(group,"Layout/Open",IndependentLayoutOpen);
        MapIndependent<IndependentLayoutSaveCommand,IndependentLayoutState>(group,"Layout/Save",IndependentLayoutSave);
        MapIndependent<IndependentVisualLayoutSaveCommand,IndependentLayoutState>(group,"Layout/Visual/Save",IndependentVisualLayoutSave);
        MapIndependent<IndependentLayoutPreviewQuery,IndependentLayoutPreview>(group,"Layout/Preview",IndependentLayoutPreview);
        MapIndependent<IndependentPrintSettingsSaveCommand,IndependentLayoutState>(group,"Print/Save",IndependentPrintSettingsSave);
        MapIndependent<IndependentPrintFontListQuery,IndependentPrintFontCatalog>(group,"Print/Fonts",IndependentPrintFontList);
        MapIndependent<IndependentPrintFontPreviewQuery,IndependentPrintFontPreview>(group,"Print/FontPreview",IndependentPrintFontPreview);
        MapIndependent<IndependentPrintPdfPreviewQuery,IndependentPrintPdfPreviewResult>(group,"Print/PdfPreview",IndependentPrintPdfPreview);
    }

    private static void MapIndependent<TRequest,TResponse>(IEndpointRouteBuilder group,string suffix,Delegate handler)
    {
        group.MapPost("Designer/IndependentReports/"+suffix,handler)
            .WithName(handler.Method.Name)
            .WithMetadata(new IndependentReportRequestMetadata(typeof(TRequest)))
            .Produces<TResponse>(200,"application/json")
            .Produces<IndependentReportHttpError>(400,"application/json")
            .Produces<IndependentReportHttpError>(413,"application/json")
            .Produces<IndependentReportHttpError>(415,"application/json")
            .Produces<IndependentReportHttpError>(500,"application/json");
    }

    // Never let raw parser/DB exceptions or SQL-bearing request objects escape these routes.
    private static async Task<IResult> DraftResponse<T>(HttpContext context,Func<Task<T>> work)
    {
        context.Response.Headers.CacheControl="no-store";
        try{return Results.Ok(await work());}
        catch(OperationCanceledException) when(context.RequestAborted.IsCancellationRequested){throw;}
        catch(Application.Common.Exceptions.ServiceExeption ex){return Results.BadRequest(new{message=((Exception)ex).Message});}
        catch(Exception){return Results.Json(new{message="عملیات پیش‌نویس کوئری ناموفق بود."},statusCode:500);}
    }

    public Task<IResult> CustomQueryAccess(ISender sender,HttpContext context,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryAccessQuery(),ct));
    public Task<IResult> CustomQueryList(ISender sender,HttpContext context,Guid catalogGuid,CancellationToken ct,int page=1)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryListQuery(catalogGuid,page),ct));
    public Task<IResult> CustomQueryAnalyze(ISender sender,HttpContext context,CustomQueryDraft draft,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryAnalyzeCommand(draft),ct));
    public Task<IResult> CustomQueryPreview(ISender sender,HttpContext context,CustomQueryPreviewCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> QueryDesignList(ISender sender,HttpContext context,QueryReportDesignListQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> QueryDesignCreate(ISender sender,HttpContext context,QueryReportDesignCreateCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> QueryDesignRead(ISender sender,HttpContext context,QueryReportDesignReadQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> QueryDesignPreview(ISender sender,HttpContext context,QueryReportDesignPreviewQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));

    public Task<IResult> CompositionInspect(ISender sender,HttpContext context,CompositionInspectQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> CompositionVerify(ISender sender,HttpContext context,CompositionVerifyQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> CompositionSample(ISender sender,HttpContext context,CompositionSampleQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ComposedCreate(ISender sender,HttpContext context,ComposedCreateCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> ComposedList(ISender sender,HttpContext context,ComposedListQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ComposedOpen(ISender sender,HttpContext context,ComposedOpenQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ComposedRead(ISender sender,HttpContext context,ComposedReadQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ComposedPreview(ISender sender,HttpContext context,ComposedPreviewQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));

    public Task<IResult> ParameterProfileTargets(ISender sender,HttpContext context,ParameterProfileTargetsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileValidate(ISender sender,HttpContext context,ParameterProfileValidateCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> ParameterProfileCreate(ISender sender,HttpContext context,ParameterProfileCreateCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> ParameterProfileList(ISender sender,HttpContext context,ParameterProfileListQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileOpen(ISender sender,HttpContext context,ParameterProfileOpenQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileFkSuggestions(ISender sender,HttpContext context,ParameterProfileFkSuggestionsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileOptions(ISender sender,HttpContext context,ParameterProfileOptionsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileSavedOptions(ISender sender,HttpContext context,ParameterProfileSavedOptionsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileDependentOptions(ISender sender,HttpContext context,ParameterProfileDependentOptionsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileQueryOptions(ISender sender,HttpContext context,ParameterProfileQueryOptionsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileQuerySourceColumns(ISender sender,HttpContext context,ParameterProfileQuerySourceColumnsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileQuerySourceInputs(ISender sender,HttpContext context,ParameterProfileQuerySourceInputsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfileBoundQuerySourceColumns(ISender sender,HttpContext context,ParameterProfileBoundQuerySourceColumnsQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));
    public Task<IResult> ParameterProfilePreview(ISender sender,HttpContext context,ParameterProfilePreviewQuery query,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(query,ct));

    public Task<IResult> IndependentDraftCapture(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftCaptureCommand,IndependentReportDraftDto>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftRead(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftReadQuery,IndependentReportDraftDto>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftDiscard(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftDiscardCommand,bool>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftValidate(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftValidateCommand,IndependentReportDraftValidation>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftOptions(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftOptionsQuery,ReportParameterLookupPage>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftQuerySourceInputs(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftQuerySourceInputsQuery,QueryLookupInputCatalog>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftQuerySourceColumns(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentDraftBoundQuerySourceColumns(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentDraftBoundQuerySourceColumnsQuery,CustomQueryVerifiedMetadata>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentReportCreate(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentReportCreateCommand,IndependentReportDraftSaved>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentReportList(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentReportListQuery,IndependentReportDesignPage>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentReportDefinition(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentReportDefinitionQuery,IndependentReportSavedDefinition>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentReportOptions(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentReportOptionsQuery,ReportParameterLookupPage>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentReportPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentReportPreviewQuery,IndependentReportPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPivotPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPivotPreviewQuery,ReportPivotResult>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentAdvancedPivotPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentAdvancedPivotPreviewQuery,ReportAdvancedPivotResult>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentSavedPivotPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentSavedPivotPreviewQuery,Application.Core.Report_core.Queries.IndependentSavedPivotPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPivotSave(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPivotSaveCommand,IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentExpressionCatalog(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentExpressionCatalogQuery,Application.Core.Report_core.Queries.IndependentExpressionCatalog>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentExpressionValidate(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentExpressionValidateQuery,Application.Core.Report_core.Queries.IndependentExpressionValidation>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentExpressionPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentExpressionPreviewQuery,Application.Core.Report_core.Queries.IndependentExpressionPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentExpressionSave(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentExpressionSaveCommand,Application.Core.Report_core.Queries.IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentSavedExpressionPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentSavedExpressionPreviewQuery,Application.Core.Report_core.Queries.IndependentSavedExpressionPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentLayoutOpen(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentLayoutOpenQuery,IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentLayoutSave(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentLayoutSaveCommand,IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentVisualLayoutSave(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentVisualLayoutSaveCommand,IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentLayoutPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentLayoutPreviewQuery,IndependentLayoutPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPrintSettingsSave(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPrintSettingsSaveCommand,IndependentLayoutState>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPrintFontList(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPrintFontListQuery,IndependentPrintFontCatalog>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPrintFontPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPrintFontPreviewQuery,IndependentPrintFontPreview>(context,(request,token)=>sender.Send(request,token),ct);
    public Task<IResult> IndependentPrintPdfPreview(ISender sender,HttpContext context,CancellationToken ct)
        =>IndependentReportHttp.Run<IndependentPrintPdfPreviewQuery,IndependentPrintPdfPreviewResult>(context,(request,token)=>sender.Send(request,token),ct);

    public Task<IResult> CustomQueryCreate(ISender sender,HttpContext context,CustomQueryDraft draft,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryCreateCommand(draft),ct));
    public Task<IResult> CustomQueryRead(ISender sender,HttpContext context,Guid queryGuid,Guid? revisionGuid,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryReadQuery(queryGuid,revisionGuid),ct));
    public Task<IResult> CustomQuerySave(ISender sender,HttpContext context,CustomQuerySaveCommand command,CancellationToken ct)
        =>DraftResponse(context,()=>sender.Send(command,ct));
    public Task<IResult> CustomQueryHistory(ISender sender,HttpContext context,Guid queryGuid,CancellationToken ct,int page=1)
        =>DraftResponse(context,()=>sender.Send(new CustomQueryHistoryQuery(queryGuid,page),ct));

    public async Task<IResult> Export(ISender sender,Guid reportGuid,string format,ExportRequest request,HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        var file=await sender.Send(new ExportReportQuery(reportGuid,format,request.Filters,request.SavedPivotRevision),ct);
        return Results.File(file.Content,file.ContentType,file.FileName);
    }
    public async Task<Ok<Application.Core.Report_core.Queries.ExportPdfData>> ExportPdfData(ISender sender,Guid reportGuid,ExportRequest request,HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new ExportPdfQuery(reportGuid,request.Filters,request.SavedPivotRevision,request.IncludeCharts,request.IncludePrintFont),ct));
    }

    public sealed record ChartFilterRequest(Guid? ChartGuid,List<RuntimeValue>? Filters);
    public async Task<Ok<IReadOnlyList<ChartData>>> ReadFilteredCharts(ISender sender,Guid reportGuid,ChartFilterRequest request,CancellationToken ct)
        =>TypedResults.Ok(await sender.Send(new ReadReportChartsQuery(reportGuid,request.ChartGuid,request.Filters),ct));
    public async Task<Ok<FilterDesignDto>> GetFilterDesign(ISender sender,Guid reportGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new GetFilterDesignQuery(reportGuid),ct));
    public async Task<Ok<FilterDesignDto>> SaveFilterDesign(ISender sender,SaveFilterDesignCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<LookupPage>> GetLookupOptions(ISender sender,Guid reportGuid,Guid filterGuid,CancellationToken ct,string? search=null,int page=1)
        =>TypedResults.Ok(await sender.Send(new ReportLookupQuery(reportGuid,filterGuid,search,page),ct));
    public async Task<Ok<IReadOnlyList<RuntimeFilterDto>>> GetRuntimeFilters(ISender sender,Guid reportGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new GetRuntimeFiltersQuery(reportGuid),ct));

    public async Task<Ok<ChartDesignDto>> GetChartDesign(ISender sender,Guid reportGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new GetChartDesignQuery(reportGuid),ct));
    public async Task<Ok<ChartDesignDto>> SaveChartDesign(ISender sender,SaveChartDesignCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<IReadOnlyList<ChartData>>> ReadCharts(ISender sender,Guid reportGuid,Guid? chartGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new ReadReportChartsQuery(reportGuid,chartGuid),ct));
    public sealed record ChartPreviewRequest(Guid Guid,string Title,string Type,Guid? DimensionGuid,List<Guid> MeasureGuids,bool ShowLegend,bool ShowValues,
        Guid? PivotMeasureGuid=null,bool PivotTranspose=false,List<RuntimeValue>? Filters=null)
    {
        public ChartDefinition Definition()=>new(Guid,Title,Type,DimensionGuid,MeasureGuids,ShowLegend,ShowValues)
            {PivotMeasureGuid=PivotMeasureGuid,PivotTranspose=PivotTranspose};
    }
    public async Task<Ok<ChartData>> PreviewChart(ISender sender,Guid reportGuid,ChartPreviewRequest request,CancellationToken ct)
        =>TypedResults.Ok(await sender.Send(new PreviewChartCommand(reportGuid,request.Definition(),request.Filters),ct));

    public async Task<Ok<IReadOnlyList<DesignerItem>>> DesignerCatalogs(ISender sender,HttpContext context,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new DesignerCatalogsQuery(),ct));
    }
    public async Task<Ok<IReadOnlyList<DesignerItem>>> ReportDesignerSources(ISender sender,HttpContext context,Guid catalogGuid,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new DesignerSourcesQuery(catalogGuid),ct));
    }
    public async Task<Ok<SemanticSourceDescriptor>> ReportDesignerSourceDescriptor(ISender sender,HttpContext context,Guid sourceGuid,CancellationToken ct)
    {
        context.Response.Headers.CacheControl="no-store";
        return TypedResults.Ok(await sender.Send(new SemanticSourceDescriptorQuery(sourceGuid),ct));
    }
    public async Task<Ok<IReadOnlyList<DesignerItem>>> ReportDesignerRelationFields(ISender sender,Guid reportGuid,Guid targetGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new DesignerRelationFieldsQuery(reportGuid,targetGuid),ct));
    public async Task<Ok<DesignerRelationMutationResult>> ReportDesignerRelationMutation(ISender sender,DesignerRelationMutationCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<RelatedSelectionDto>> ReportDesignerRelatedSelection(ISender sender,Guid reportGuid,Guid joinGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new GetRelatedSelectionQuery(reportGuid,joinGuid),ct));
    public async Task<Ok<RelatedSelectionDto>> ReportDesignerSaveRelatedSelection(ISender sender,SaveRelatedSelectionCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<DesignerSettingsDto>> DesignerSettings(ISender sender,Guid reportGuid,CancellationToken ct,bool? includePrintFonts=null,string? fontFamilyId=null,string? fontVersionId=null)=>TypedResults.Ok(await sender.Send(new GetDesignerSettingsQuery(reportGuid,includePrintFonts==true,fontFamilyId,fontVersionId),ct));
    public async Task<Ok<DesignerSettingsDto>> SaveDesignerSettings(ISender sender,SaveDesignerSettingsCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<DesignerOutput>> DesignerGraph(ISender sender,Guid reportGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new DesignerOutputQuery(reportGuid),ct));
    public async Task<Ok<DesignerOutput>> DesignerSave(ISender sender,SaveDesignerOutputCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<IReadOnlyList<DesignerPath>>> DesignerPaths(ISender sender,Guid reportGuid,Guid targetGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new DesignerPathsQuery(reportGuid,targetGuid),ct));
    public async Task<Ok<DesignerFilterDesign>> DesignerFilters(ISender sender,Guid reportGuid,CancellationToken ct)=>TypedResults.Ok(await sender.Send(new DesignerFiltersQuery(reportGuid),ct));
    public async Task<Ok<DesignerFilterDesign>> DesignerSaveFilters(ISender sender,SaveDesignerFiltersCommand command,CancellationToken ct)=>TypedResults.Ok(await sender.Send(command,ct));

    public async Task<Ok<OutputColumnsDto>> GetOutputColumns(ISender sender,Guid reportGuid,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(new GetOutputColumnsQuery(reportGuid),ct));
    public async Task<Ok<OutputColumnsDto>> SaveOutputColumns(ISender sender,SaveOutputColumnsCommand command,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(command,ct));
    public async Task<Ok<ReportPreviewDto>> Preview(ISender sender,Guid reportGuid,ReportGetResultQuery request,CancellationToken ct)
        => TypedResults.Ok(SemanticLabels.Preview(await sender.Send(new ReportPreviewQuery(reportGuid,request.PageNumber,request.PageSize,request.Filters,request.Pivot,request.SavedPivotRevision,request.UseSavedPivot),ct)));

    public async Task<Ok<OutputDesignDto>> GetOutputDesign(ISender sender,Guid reportGuid,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(new GetOutputDesignQuery(reportGuid),ct));
    public async Task<Ok<OutputDesignDto>> SaveOutputDesign(ISender sender,SaveOutputDesignCommand command,CancellationToken ct)
        => TypedResults.Ok(await sender.Send(command,ct));

    [OpenApiOperation("", "دریافت کانفیگ جدول گززارش")]
    public async Task<Ok<ICollection<TableConfig>>> GetTableConfig(ISender sender, Guid reportId)
    {
        var Response = await sender.Send(new ReportGetTableConfigQuery(reportId));
        return TypedResults.Ok(Response);
    }
    [OpenApiOperation("", "واکشی اطلاعات گزارش")]
    public async Task<Ok<PaginatedList<object>>> GetQueryResult(ISender sender, Guid reportId,ReportGetResultQuery rgrq)
    {
        var Response = await sender.Send(new ReportGetResultQuery(reportId,rgrq.PageNumber,rgrq.PageSize){Filters=rgrq.Filters});
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "دریافت کوری گزارش")]
    public async Task<Ok<ReportGetQueryDTO>> GetQuery(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new ReportGetQueryQuery(Guid));
        Response.Query=Response.Query.TrimEnd().TrimEnd(';')+ReportResultRules.OrderClause(Response.Sort);
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت گزارش جدید با دیزاینر")]
    public async Task<Created<Guid>> CreateFromDesigner(ISender sender, ReportCreateFromDesignerCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Report)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "نمایش کامل لیست گزارش ها")]
    public async Task<Ok<List<ReportFindAllDTO>>> ReportFindAll(ISender sender)
    {
        var result = await sender.Send(new ReportFindAllQuery());
        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "نمایش صفحه بندی شده ی لیست گزارش ها")]
    public async Task<Ok<PaginatedList<ReportWithPaginationDTO>>> GetReportWithPagination(ISender sender,HttpContext context,
        ReportWithPaginationQuery query)
    {
        if(query.IncludeIndependent)context.Response.Headers.CacheControl="no-store";
        var result = await sender.Send(query);

        return TypedResults.Ok(result);
    }

    [OpenApiOperation("", "واکشی گزارش با کلید")]
    public async Task<Ok<ReportFindByIdDTO>> GetReportById(ISender sender, Guid Guid)
    {
        var Response = await sender.Send(new ReportFindByIdQuery(Guid));
        return TypedResults.Ok(Response);
    }

    [OpenApiOperation("", "ثبت گزارش جدید")]
    public async Task<Created<Guid>> CreateReport(ISender sender, CreateReportCommand command)
    {
        var Guid = await sender.Send(command);

        return TypedResults.Created($"/{nameof(Report)}/{Guid}", Guid);
    }

    [OpenApiOperation("", "ویرایش گزارش")]
    public async Task<Results<NoContent, BadRequest>> UpdateReport(ISender sender, UpdateReportCommand command)
    {
        await sender.Send(command);

        return TypedResults.NoContent();
    }

    [OpenApiOperation("", "حذف گزارش")]
    public async Task<NoContent> DeleteReport(ISender sender, Guid Guid)
    {
        await sender.Send(new DeleteReportCommand(Guid));

        return TypedResults.NoContent();
    }
}
