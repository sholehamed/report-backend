using Application.Common.Exceptions;
using Dapper;

namespace Application.Core.Report_core.Queries;

public sealed record LookupProjection(Guid ValueFieldGuid,Guid LabelFieldGuid,List<FieldTransformation>? Transformations=null);
public sealed record LookupPage(IReadOnlyList<FilterOption> Options,bool HasMore,int Page);
public sealed record ReportLookupQuery(Guid ReportGuid,Guid FilterGuid,string? Search=null,int Page=1):IRequest<LookupPage>;

public static class ReportLookupSql
{
    // Match the existing invariant predicate parser. Floating point lookup keys are excluded.
    public static void ValidateTypes(FilterBinding value,FilterBinding label)
    {
        if(ReportFilterSql.Type(value.SqlType) is not ("number" or "text" or "guid" or "boolean")||value.SqlType is 59 or 62||
           ReportFilterSql.Type(label.SqlType)=="other")
            throw new ServiceExeption("نوع فیلد مقدار یا عنوان برای گزینه‌های پویا معتبر نیست.");
    }
    public static string Projection(LookupProjection projection,Func<Guid,FilterBinding> bind,List<DapperParam> args)
    {
        var value=ReportExpressionSql.Apply(bind(projection.ValueFieldGuid),projection.Transformations,args);
        var label=projection.LabelFieldGuid==projection.ValueFieldGuid?value:bind(projection.LabelFieldGuid);
        return Projection(value,label);
    }
    public static string Projection(FilterBinding value,FilterBinding label)
    {
        ValidateTypes(value,label);
        string ConvertText(FilterBinding b)=>"CONVERT(nvarchar(max),"+b.Sql+(b.SqlType is 60 or 122?",2":b.SqlType is 40 or 42 or 58 or 61?",126":"")+")";
        return ConvertText(value)+" AS [lookup_value], "+ConvertText(label)+" AS [lookup_label]";
    }
    public static string SearchPattern(string text)=>"%"+text.Replace("~","~~").Replace("%","~%").Replace("_","~_").Replace("[","~[")+"%";
    public static string Build(string rowSql)
    {
        // Do not truncate values; enforce transport limits before grouping.
        // Choose one deterministic display label per value.
        return """
            SELECT [Value],[Label] FROM (
                SELECT CONVERT(nvarchar(256),[lookup_value]) AS [Value],
                       MIN(CONVERT(nvarchar(256),COALESCE(NULLIF([lookup_label],N''),[lookup_value]))) AS [Label]
                FROM (
            """+rowSql.Trim().TrimEnd(';')+"""
            
                ) AS [lookup_rows]
                WHERE [lookup_value] IS NOT NULL AND LEN([lookup_value])>0 AND DATALENGTH([lookup_value])<=512
                GROUP BY CONVERT(nvarchar(256),[lookup_value])
            ) AS [lookup_options]
            WHERE (@lookupSearch IS NULL OR [Label] LIKE @lookupSearch ESCAPE '~' OR [Value] LIKE @lookupSearch ESCAPE '~')
            ORDER BY [Label],[Value]
            OFFSET @lookupOffset ROWS FETCH NEXT @lookupTake ROWS ONLY;
            """;
    }
}
public sealed class ReportLookupHandler(ISender sender,ReportFilterService filters,ReportResultService execution,DapperRepository repository)
    :IRequestHandler<ReportLookupQuery,LookupPage>
{
    public async Task<LookupPage> Handle(ReportLookupQuery request,CancellationToken ct)
    {
        if(request.Page<1||request.Page>100000||request.Search?.Length>128)
            throw new ServiceExeption("جستجو یا شماره صفحه گزینه‌ها معتبر نیست.");
        var definitions=await filters.Runtime(request.ReportGuid,ct);
        var filter=definitions.SingleOrDefault(f=>f.Definition.Guid==request.FilterGuid)?.Definition;
        if(filter?.LookupLabelFieldGuid is not Guid label)throw new ServiceExeption("فیلتر انتخابی پویا یافت نشد یا قابل استفاده نیست.");
        var compiled=await sender.Send(new ReportGetQueryQuery(request.ReportGuid,null,new(filter.FieldGuid,label,filter.Transformations)),ct);
        var parameters=new DynamicParameters();
        foreach(var p in await execution.Parameters(compiled))parameters.Add(p.Name.TrimStart('@'),p.Value);
        parameters.Add("lookupSearch",string.IsNullOrWhiteSpace(request.Search)?null:ReportLookupSql.SearchPattern(request.Search.Trim()),System.Data.DbType.String);
        parameters.Add("lookupOffset",(request.Page-1)*50);parameters.Add("lookupTake",51);
        var rows=(await repository.Connection.QueryAsync<FilterOption>(new CommandDefinition(ReportLookupSql.Build(compiled.Query),parameters,commandTimeout:60,cancellationToken:ct))).ToList();
        return new(rows.Take(50).ToList(),rows.Count>50,request.Page);
    }
}
