using System.Data.Common;
using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Application.Common.Exceptions;
using Dapper;

namespace Application.Core.Report_core.Queries;

public sealed record ExportRequest(List<RuntimeValue>? Filters,string? SavedPivotRevision=null,bool? IncludeCharts=null,bool? IncludePrintFont=null);
public sealed record ExportReportQuery(Guid ReportGuid,string Format,IReadOnlyList<RuntimeValue>? Filters,string? SavedPivotRevision=null):IRequest<ReportExportResult>;
public sealed record ReportExportResult(Stream Content,string ContentType,string FileName);
public sealed record ExportPdfData(string Title,IReadOnlyList<string> Headers,IReadOnlyList<string[]> Rows)
{
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PivotRowHeaders{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReportPrintTemplate? PrintTemplate{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public ReportPrintFontPreview? PrintFont{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<ChartData>? Charts{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public long? PivotSourceRows{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<int>? PivotSubtotalRows{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public string? PivotMeasureTitle{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IReadOnlyList<string?>>? PivotRowKeys{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<IReadOnlyList<string?>>? PivotColumnKeys{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
    public int PivotColumnDepth{get;init;}
    [System.Text.Json.Serialization.JsonIgnore(Condition=System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
    public IReadOnlyList<string>? PivotMeasureLabels{get;init;}
}
public sealed record ExportPdfQuery(Guid ReportGuid,IReadOnlyList<RuntimeValue>? Filters,string? SavedPivotRevision=null,bool? IncludeCharts=null,bool? IncludePrintFont=null):IRequest<ExportPdfData>;

public sealed class ReportExportService(IApplicationDbContext db,ISender sender,ReportResultService execution,DapperRepository repository,ReportPrintFontService? fonts=null)
{
    // Common browser PDF budget for regular and saved-query reports. This is
    // a safety ceiling, not the interactive page size or old 1000-row cap.
    public const int BrowserPdfMaxRows=100_000;
    public const int BrowserPdfMaxCells=2_000_000;
    public const int BrowserPdfMaxCharacters=32_000_000;
    public static int RowLimit(string format,int columns)
    {
        if(columns<1||columns>500)throw new ServiceExeption("تعداد ستون‌های خروجی معتبر نیست.");
        return format=="pdf"?Math.Min(BrowserPdfMaxRows,BrowserPdfMaxCells/columns):int.MaxValue;
    }
    public static string BuildSql(string selectSql,IReadOnlyList<TableConfig> columns,bool limited=false,IReadOnlyList<ResultSort>? sort=null)
    {
        if(columns.Count==0)throw new ServiceExeption("ستون خروجی وجود ندارد.");
        var projection=string.Join(",",columns.Select(c=>"[export_rows]."+SqlSourceMetadata.Quote(c.Name)));
        return (limited?"SELECT TOP (@exportLimit) ":"SELECT ")+projection+" FROM ("+selectSql.Trim().TrimEnd(';')+") AS [export_rows]"+ReportResultRules.OrderClause(sort,"export_rows");
    }
    private async Task<(string Title,List<TableConfig> Columns,List<object?[]> Rows,ReportPrintTemplate? PrintTemplate,IReadOnlyList<ChartData>? Charts)> Read(Guid id,string format,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct,bool? includeCharts)
    {
        var report=await db.Report.AsNoTracking().Where(r=>r.GUID==id).Select(r=>new{r.Name,r.DesignerSettingsJson,r.ChartsJson}).SingleOrDefaultAsync(ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        var compiled=await sender.Send(new ReportGetQueryQuery(id,filters),ct);
        var columns=compiled.Columns;var limit=RowLimit(format,columns.Count);
        var parameters=new DynamicParameters();
        foreach(var p in await execution.Parameters(compiled))parameters.Add(p.Name.TrimStart('@'),p.Value);
        parameters.Add("exportLimit",limit+1);
        var sql=BuildSql(compiled.Query,columns,true,compiled.Sort);
        var rows=new List<object?[]>();long chars=0;
        using var reader=await repository.Connection.ExecuteReaderAsync(new CommandDefinition(sql,parameters,commandTimeout:120,cancellationToken:ct));
        while(reader is DbDataReader asyncReader?await asyncReader.ReadAsync(ct):reader.Read())
        {
            ct.ThrowIfCancellationRequested();
            if(rows.Count>=limit)throw new ServiceExeption($"نتیجه از سقف {limit} ردیف برای این خروجی بیشتر است؛ فیلتر گزارش را محدود کنید.");
            var row=new object?[columns.Count];
            for(var i=0;i<columns.Count;i++)
            {
                var value=reader.GetValue(i);row[i]=value==DBNull.Value?null:value;
                var length=ReportExportWriter.Display(row[i]).Length;
                if(length>(format=="pdf"?1024:32767))throw new ServiceExeption("طول یکی از مقادیر از ظرفیت خروجی بیشتر است؛ ستون را محدود کنید.");
                chars+=length;
                if(chars>(format=="pdf"?BrowserPdfMaxCharacters:16000000))throw new ServiceExeption("حجم متن خروجی بیش از حد مجاز است؛ فیلتر گزارش را محدود کنید.");
            }
            rows.Add(row);
        }
        var template=ReadTemplate(report.DesignerSettingsJson);
        return(report.Name,columns,rows,template,WantCharts(template,includeCharts)?ReportPdfCharts.ProjectOrdinary(report.ChartsJson,columns,rows):null);
    }
    private static ReportPrintTemplate? ReadTemplate(string? json)=>DesignerSettingsDocument.Read(json).PrintTemplate is {} template?ReportPrintTemplateContract.Validate(template):null;
    private static bool WantCharts(ReportPrintTemplate? template,bool? requested)=>requested??(template?.ChartPlacement is "before" or "after");
    private async Task<(IndependentSavedPivotPreview Saved,string[] Headers,int ColumnDepth,LegacyPivotRequest Definition)> SavedPivot(Guid id,string revision,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct)
    {
        if(revision.Length!=64||!revision.All(Uri.IsHexDigit))throw new ServiceExeption("نسخه جدول متقاطع معتبر نیست.");
        var preview=await execution.Read(id,1,1,ct,filters,savedPivotRevision:revision);
        if(preview.Pivot==null||preview.SavedPivot==null||preview.PivotRevision!=revision)throw new ServiceExeption("جدول متقاطع در دسترس نیست.");
        var headers=preview.SavedPivot.RowOutputGuids.Select((axis,i)=>{
            var column=preview.Columns.Single(c=>c.OutputGuid==axis);
            return SemanticLabels.Title(column.PersianName,column.Name,"محور "+(i+1));
        }).ToArray();
        return (new(id,Guid.ParseExact(revision[..32],"N"),preview.Pivot),headers,preview.SavedPivot.ColumnOutputGuids.Count,preview.SavedPivot);
    }
    private async Task<ReportExportResult> PivotFile(Guid id,string format,string revision,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct)
    {
        var (saved,headers,columnDepth,_)=await SavedPivot(id,revision,filters,ct);
        byte[] bytes;
        if(format=="xlsx")
        {
            var report=await db.Report.AsNoTracking().Where(r=>r.GUID==id).Select(r=>new{r.Name,r.DesignerSettingsJson}).SingleOrDefaultAsync(ct)
                ??throw new ServiceExeption("گزارش یافت نشد.");
            bytes=IndependentPivotExcel.RenderLegacy(saved,ct,headers,columnDepth,ReadTemplate(report.DesignerSettingsJson)?.Excel,report.Name);
        }
        else bytes=IndependentPivotCsv.RenderLegacy(saved,ct,headers);
        await execution.RequirePivotRevision(id,revision,ct);
        ct.ThrowIfCancellationRequested();
        return new(new MemoryStream(bytes,false),format=="xlsx"?"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet":"text/csv; charset=utf-8",
            "pivot-"+id.ToString("N")+"."+format);
    }
    private async Task<ExportPdfData> PivotPdf(Guid id,string revision,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct,bool? includeCharts,bool? includePrintFont)
    {
        var (saved,axisHeaders,columnDepth,definition)=await SavedPivot(id,revision,filters,ct);
        var matrix=new List<string?[]>();
        IndependentPivotMatrix.VisitLegacy(saved,row=>matrix.Add(row),axisHeaders,ct);
        // The PDF viewer needs readable headings, not storage keys or repeated
        // measure names. Multiple measures receive a second line per heading.
        var headers=matrix[0].Zip(matrix[1],(a,b)=>string.IsNullOrEmpty(b)||saved.Result.Measures.Count==1?a??"":(a??"")+"\n"+b).ToArray();
        if(matrix.Count-2>RowLimit("pdf",headers.Length))throw new ServiceExeption("حجم جدول متقاطع برای PDF بیش از حد مجاز است.");
        var rows=matrix.Skip(2).Select(r=>r.Select(v=>v??"—").ToArray()).ToArray();
        if(headers.Concat(rows.SelectMany(r=>r)).Any(v=>v.Length>1024)||
            headers.Concat(rows.SelectMany(r=>r)).Sum(v=>(long)v.Length)>BrowserPdfMaxCharacters)
            throw new ServiceExeption("حجم متن جدول متقاطع برای PDF بیش از حد مجاز است.");
        var report=await db.Report.AsNoTracking().Where(r=>r.GUID==id).Select(r=>new{r.Name,r.DesignerSettingsJson,r.ChartsJson}).SingleOrDefaultAsync(ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        var template=ReadTemplate(report.DesignerSettingsJson);
        var font=await SelectedFont(template,includePrintFont,ct);
        await execution.RequirePivotRevision(id,revision,ct);
        ct.ThrowIfCancellationRequested();
        return new(report.Name,headers,rows){
            PrintTemplate=template,PrintFont=font,
            Charts=WantCharts(template,includeCharts)?ChartDocument.ProjectSavedPivot(report.ChartsJson,definition,saved.Result):null,
            PivotRowHeaders=axisHeaders.Length,PivotSourceRows=saved.Result.SourceRows,
            PivotSubtotalRows=saved.Result.Rows.Select((r,i)=>(r,i)).Where(p=>p.r.Key.Count<axisHeaders.Length).Select(p=>p.i).ToArray(),
            PivotMeasureTitle=saved.Result.Measures.Count==1?saved.Result.Measures[0].Label:null,
            PivotRowKeys=saved.Result.Rows.Select(r=>r.Key).ToArray(),PivotColumnKeys=saved.Result.Columns,
            PivotColumnDepth=columnDepth,PivotMeasureLabels=saved.Result.Measures.Select(m=>m.Label).ToArray()
        };
    }
    public async Task<ReportExportResult> Export(Guid id,string format,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct,string? savedPivotRevision=null)
    {
        if(format is not ("xlsx" or "csv"))throw new ServiceExeption("فرمت خروجی معتبر نیست.");
        if(savedPivotRevision!=null)return await PivotFile(id,format,savedPivotRevision,filters,ct);
        var report=await db.Report.AsNoTracking().Where(r=>r.GUID==id).Select(r=>new{r.Name,r.DesignerSettingsJson}).SingleOrDefaultAsync(ct)
            ??throw new ServiceExeption("گزارش یافت نشد.");
        var title=report.Name;
        var excel=format=="xlsx"?ReadTemplate(report.DesignerSettingsJson)?.Excel:null;
        var compiled=await sender.Send(new ReportGetQueryQuery(id,filters),ct);
        var columns=compiled.Columns;
        var parameters=new DynamicParameters();
        foreach(var p in await execution.Parameters(compiled))parameters.Add(p.Name.TrimStart('@'),p.Value);
        var headers=columns.Select(c=>c.PersianName??c.Name).ToArray();
        var options=new FileStreamOptions{Mode=FileMode.CreateNew,Access=FileAccess.ReadWrite,Share=FileShare.None,
            Options=FileOptions.Asynchronous|FileOptions.DeleteOnClose,BufferSize=65536};
        if(!OperatingSystem.IsWindows())options.UnixCreateMode=UnixFileMode.UserRead|UnixFileMode.UserWrite;
        var content=new FileStream(Path.Combine(Path.GetTempPath(),"report-"+Guid.NewGuid().ToString("N")+".tmp"),options);
        try
        {
            async IAsyncEnumerable<object?[]> Rows([System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken token=default)
            {
                using var reader=await repository.Connection.ExecuteReaderAsync(new CommandDefinition(BuildSql(compiled.Query,columns,sort:compiled.Sort),parameters,commandTimeout:120,cancellationToken:token));
                while(reader is DbDataReader asyncReader?await asyncReader.ReadAsync(token):reader.Read())
                {
                    token.ThrowIfCancellationRequested();
                    var row=new object?[columns.Count];
                    for(var i=0;i<columns.Count;i++){var value=reader.GetValue(i);row[i]=value==DBNull.Value?null:value;}
                    yield return row;
                }
            }
            if(format=="xlsx")await ReportExportWriter.ExcelToAsync(content,headers,Rows(ct),ct,template:excel,reportTitle:title);
            else await ReportExportWriter.CsvToAsync(content,headers,Rows(ct),ct);
            await content.FlushAsync(ct);content.Position=0;
        var name=string.Concat(title.Select(c=>char.IsControl(c)||"<>:\"/\\|?*".Contains(c)?'_':c)).Trim().Trim('.');
        if(name.Length>100)name=name[..100];
        if(string.IsNullOrWhiteSpace(name))name="report-"+id.ToString("N");
        return new(content,format=="xlsx"?"application/vnd.openxmlformats-officedocument.spreadsheetml.sheet":"text/csv; charset=utf-8",name+"."+format);
        }
        catch { await content.DisposeAsync(); throw; }
    }
    private async Task<ReportPrintFontPreview?> SelectedFont(ReportPrintTemplate? template,bool? includePrintFont,CancellationToken ct)
        =>includePrintFont!=false&&template?.Font is {} reference?await (fonts??throw new ServiceExeption("فونت قالب چاپ در دسترس نیست.")).Preview(reference,ct):null;
    public async Task<ExportPdfData> Pdf(Guid id,IReadOnlyList<RuntimeValue>? filters,CancellationToken ct,string? savedPivotRevision=null,bool? includeCharts=null,bool? includePrintFont=null)
    {
        if(savedPivotRevision!=null)return await PivotPdf(id,savedPivotRevision,filters,ct,includeCharts,includePrintFont);
        var data=await Read(id,"pdf",filters,ct,includeCharts);
        return new(data.Title,data.Columns.Select(c=>c.PersianName??c.Name).ToList(),data.Rows.Select(r=>r.Select(ReportExportWriter.Display).ToArray()).ToList()){PrintTemplate=data.PrintTemplate,Charts=data.Charts,PrintFont=await SelectedFont(data.PrintTemplate,includePrintFont,ct)};
    }
}
public sealed class ExportReportHandler(ReportExportService service):IRequestHandler<ExportReportQuery,ReportExportResult>
{
    public Task<ReportExportResult> Handle(ExportReportQuery request,CancellationToken ct)=>service.Export(request.ReportGuid,request.Format,request.Filters,ct,request.SavedPivotRevision);
}
public sealed class ExportPdfHandler(ReportExportService service):IRequestHandler<ExportPdfQuery,ExportPdfData>
{
    public Task<ExportPdfData> Handle(ExportPdfQuery request,CancellationToken ct)=>service.Pdf(request.ReportGuid,request.Filters,ct,request.SavedPivotRevision,request.IncludeCharts,request.IncludePrintFont);
}

public static class ReportExportWriter
{
    private const string Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    public static string Display(object? value)=>value switch{
        null or DBNull=>"",DateTime d=>d.ToString("yyyy-MM-dd'T'HH:mm:ss.fffffff",CultureInfo.InvariantCulture),
        DateTimeOffset d=>d.ToString("o",CultureInfo.InvariantCulture),byte[] b=>Convert.ToBase64String(b),
        bool b=>b?"true":"false",IFormattable f=>f.ToString(null,CultureInfo.InvariantCulture)??"",_=>value.ToString()??""};
    private static bool Numeric(object? value)=>value is byte or sbyte or short or ushort or int or uint or long or ulong or decimal or float or double;
    // Do not expose spreadsheet formula execution through CSV, including disguised leading whitespace.
    private static string CsvCell(object? value)
    {
        var text=Display(value);
        if(!Numeric(value)&&value is not bool)
        {
            var trimmed=text.TrimStart().TrimStart('\uFEFF').TrimStart();
            if((trimmed.Length>0&&"=+-@＝＋－＠".Contains(trimmed[0]))||text.StartsWith('\t')||text.StartsWith('\r')||text.StartsWith('\n'))text="'"+text;
        }
        return "\""+text.Replace("\"","\"\"")+"\"";
    }
    private static async IAsyncEnumerable<object?[]> AsyncRows(IEnumerable<object?[]> rows)
    {
        await Task.CompletedTask;
        foreach(var row in rows)yield return row;
    }
    public static byte[] Csv(IReadOnlyList<string> headers,IEnumerable<object?[]> rows,CancellationToken ct=default)
    {
        using var stream=new MemoryStream();
        CsvToAsync(stream,headers,AsyncRows(rows),ct).GetAwaiter().GetResult();
        return stream.ToArray();
    }
    public static async Task CsvToAsync(Stream stream,IReadOnlyList<string> headers,IAsyncEnumerable<object?[]> rows,CancellationToken ct=default)
    {
        await using var writer=new StreamWriter(stream,new UTF8Encoding(true),65536,true){NewLine="\r\n"};
        await writer.WriteLineAsync(string.Join(",",headers.Select(CsvCell)).AsMemory(),ct);
        await foreach(var row in rows.WithCancellation(ct))
            await writer.WriteLineAsync(string.Join(",",row.Select(CsvCell)).AsMemory(),ct);
    }
    private static void Entry(ZipArchive zip,string path,string content)
    {
        using var writer=new StreamWriter(zip.CreateEntry(path,CompressionLevel.Fastest).Open(),new UTF8Encoding(false));writer.Write(content);
    }
    private static string Column(int i)
    {
        string name="";for(i++;i>0;i=(i-1)/26)name=(char)('A'+(i-1)%26)+name;return name;
    }
    private static bool ExcelNumber(object? value,string text)
    {
        if(!Numeric(value))return false;
        // Excel stores 15 significant decimal digits; retain larger IDs/precise decimals as text.
        if(value is double d&&!double.IsFinite(d)||value is float f&&!float.IsFinite(f))return false;
        if(value is byte or sbyte or short or ushort or int or uint or long or ulong)
            return text.TrimStart('-','+').Length<=15;
        var mantissa=text.Split('E','e')[0].Replace("-","").Replace("+","").Replace(".","").TrimStart('0').TrimEnd('0');
        return mantissa.Length<=15;
    }
    private static void Cell(XmlWriter x,int col,int row,object? value,int style)
    {
        x.WriteStartElement("c",Ns);x.WriteAttributeString("r",Column(col)+row.ToString(CultureInfo.InvariantCulture));
        if(style!=0)x.WriteAttributeString("s",style.ToString(CultureInfo.InvariantCulture));
        var text=Display(value);
        if(value is bool b){x.WriteAttributeString("t","b");x.WriteElementString("v",Ns,b?"1":"0");}
        else if(ExcelNumber(value,text)){x.WriteElementString("v",Ns,text);}
        else if(value!=null&&value!=DBNull.Value)
        {
            // inlineStr is always text, never a formula. Escape OOXML's literal escape syntax.
            text=System.Text.RegularExpressions.Regex.Replace(text,@"_x[0-9a-fA-F]{4}_",m=>"_x005F_"+m.Value[1..]);
            try{XmlConvert.VerifyXmlChars(text);}catch(XmlException){throw new ServiceExeption("یکی از مقادیر حاوی نویسه غیرقابل ذخیره در Excel است.");}
            if(text.Length>32767)throw new ServiceExeption("طول متن از ظرفیت سلول Excel بیشتر است.");
            x.WriteAttributeString("t","inlineStr");x.WriteStartElement("is",Ns);x.WriteStartElement("t",Ns);
            x.WriteAttributeString("xml","space","http://www.w3.org/XML/1998/namespace","preserve");
            x.WriteString(text);x.WriteEndElement();x.WriteEndElement();
        }
        x.WriteEndElement();
    }
    public static byte[] Excel(IReadOnlyList<string> headers,IEnumerable<object?[]> rows,CancellationToken ct=default,ReportExcelTemplate? template=null,string reportTitle="")
    {
        using var stream=new MemoryStream();
        ExcelToAsync(stream,headers,AsyncRows(rows),ct,template:template,reportTitle:reportTitle).GetAwaiter().GetResult();
        return stream.ToArray();
    }
    public static async Task ExcelToAsync(Stream stream,IReadOnlyList<string> headers,IAsyncEnumerable<object?[]> rows,CancellationToken ct=default,int maxDataRows=1048575,ReportExcelTemplate? template=null,string reportTitle="")
    {
        if(maxDataRows<1||maxDataRows>1048575)throw new ArgumentOutOfRangeException(nameof(maxDataRows));
        if(template!=null)template=ReportExcelTemplateContract.Validate(template);
        var hasTitle=template?.ShowTitle==true;
        var headerRow=hasTitle?2:1;
        maxDataRows=Math.Min(maxDataRows,1048576-headerRow);
        using var zip=new ZipArchive(stream,ZipArchiveMode.Create,true);
        int sheet=0,rn=headerRow;XmlWriter? current=null;
        void OpenSheet()
        {
            sheet++;
            var x=XmlWriter.Create(zip.CreateEntry($"xl/worksheets/sheet{sheet}.xml",CompressionLevel.Fastest).Open(),new XmlWriterSettings{Encoding=new UTF8Encoding(false),CloseOutput=true});
            current=x;
            x.WriteStartDocument();x.WriteStartElement("worksheet",Ns);
            x.WriteStartElement("sheetViews",Ns);x.WriteStartElement("sheetView",Ns);x.WriteAttributeString("rightToLeft","1");x.WriteAttributeString("workbookViewId","0");
            if(template!=null)x.WriteAttributeString("showGridLines","0");
            if(template?.FreezeHeaders!=false)
            {
                x.WriteStartElement("pane",Ns);x.WriteAttributeString("ySplit",headerRow.ToString(CultureInfo.InvariantCulture));
                x.WriteAttributeString("topLeftCell","A"+(headerRow+1));x.WriteAttributeString("activePane","bottomLeft");x.WriteAttributeString("state","frozen");x.WriteEndElement();
            }
            x.WriteEndElement();x.WriteEndElement();
            if(template!=null){x.WriteStartElement("sheetFormatPr",Ns);x.WriteAttributeString("defaultRowHeight",(template.FontSize+8).ToString(CultureInfo.InvariantCulture));x.WriteEndElement();}
            x.WriteStartElement("cols",Ns);for(var i=0;i<headers.Count;i++){x.WriteStartElement("col",Ns);x.WriteAttributeString("min",(i+1).ToString());x.WriteAttributeString("max",(i+1).ToString());x.WriteAttributeString("width",(template?.ColumnWidth??Math.Clamp(headers[i].Length+4,15,40)).ToString(CultureInfo.InvariantCulture));x.WriteAttributeString("customWidth","1");x.WriteEndElement();}x.WriteEndElement();
            x.WriteStartElement("sheetData",Ns);rn=headerRow;
            if(hasTitle)
            {
                x.WriteStartElement("row",Ns);x.WriteAttributeString("r","1");x.WriteAttributeString("ht",(template!.FontSize+17).ToString(CultureInfo.InvariantCulture));x.WriteAttributeString("customHeight","1");
                for(var i=0;i<headers.Count;i++)Cell(x,i,1,i==0?ReportExcelStyles.ResolveTitle(template,reportTitle):null,ReportExcelStyles.Title);
                x.WriteEndElement();
            }
            x.WriteStartElement("row",Ns);x.WriteAttributeString("r",rn.ToString(CultureInfo.InvariantCulture));for(var i=0;i<headers.Count;i++)Cell(x,i,rn,headers[i],template==null?1:ReportExcelStyles.Header);x.WriteEndElement();

        }
        void CloseSheet()
        {
            var x=current!;
            try
            {
                x.WriteEndElement();
                if(template?.AutoFilter!=false){x.WriteStartElement("autoFilter",Ns);x.WriteAttributeString("ref","A"+headerRow+":"+Column(headers.Count-1)+rn);x.WriteEndElement();}
                if(hasTitle&&headers.Count>1){x.WriteStartElement("mergeCells",Ns);x.WriteAttributeString("count","1");x.WriteStartElement("mergeCell",Ns);x.WriteAttributeString("ref","A1:"+Column(headers.Count-1)+"1");x.WriteEndElement();x.WriteEndElement();}
                x.WriteEndElement();x.WriteEndDocument();
            }
            finally{current=null;x.Dispose();}
        }
        try
        {
            OpenSheet();
            await foreach(var row in rows.WithCancellation(ct))
            {
                ct.ThrowIfCancellationRequested();
                if(rn-headerRow==maxDataRows){CloseSheet();OpenSheet();}
                var x=current!;rn++;x.WriteStartElement("row",Ns);x.WriteAttributeString("r",rn.ToString(CultureInfo.InvariantCulture));
                for(var i=0;i<headers.Count;i++)Cell(x,i,rn,row[i],template==null?0:ReportExcelStyles.Body(template,rn-headerRow,Numeric(row[i])));
                x.WriteEndElement();
            }
            CloseSheet();
        }
        finally{current?.Dispose();}
        var types=new StringBuilder("""<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/><Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>""");
        var workbook=new StringBuilder("""<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships"><bookViews><workbookView/></bookViews><sheets>""");
        var rels=new StringBuilder("""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">""");
        for(var i=1;i<=sheet;i++)
        {
            types.Append($"<Override PartName=\"/xl/worksheets/sheet{i}.xml\" ContentType=\"application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml\"/>");
            workbook.Append($"<sheet name=\"Report {i}\" sheetId=\"{i}\" r:id=\"rId{i}\"/>");
            rels.Append($"<Relationship Id=\"rId{i}\" Type=\"{Rel}/worksheet\" Target=\"worksheets/sheet{i}.xml\"/>");
        }
        types.Append("</Types>");workbook.Append("</sheets></workbook>");
        rels.Append($"<Relationship Id=\"rId{sheet+1}\" Type=\"{Rel}/styles\" Target=\"styles.xml\"/></Relationships>");
        Entry(zip,"[Content_Types].xml",types.ToString());Entry(zip,"xl/workbook.xml",workbook.ToString());Entry(zip,"xl/_rels/workbook.xml.rels",rels.ToString());
            Entry(zip,"_rels/.rels","""<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/></Relationships>""");
            Entry(zip,"xl/styles.xml",template!=null?ReportExcelStyles.Create(template).ToString(System.Xml.Linq.SaveOptions.DisableFormatting):"""<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><fonts count="2"><font><sz val="11"/><name val="Calibri"/></font><font><b/><sz val="11"/><color rgb="FFFFFFFF"/><name val="Calibri"/></font></fonts><fills count="3"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF176E69"/><bgColor indexed="64"/></patternFill></fill></fills><borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders><cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs><cellXfs count="2"><xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/><xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1"/></cellXfs><cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles></styleSheet>""");
    }
}
