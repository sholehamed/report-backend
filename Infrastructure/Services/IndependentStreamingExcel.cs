using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Application.Core.Report_core.Queries;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Services;

// Caller-owned private output. Discard the entire file on any exception.
public sealed class IndependentStreamingExcel(IndependentExternalGroupEvaluator groups,IConfiguration configuration,bool includeIndex=true)
{
    private const string Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel="http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Types="http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    private static string N(long n)=>n.ToString(Inv);
    private static void Start(XmlWriter x,string name)=>x.WriteStartElement(name,Ns);
    private static void Attr(XmlWriter x,string name,string value)=>x.WriteAttributeString(name,value);
    private static string Address(int row,int col)
    {
        if(row is <1 or >1048576||col is <1 or >16384)throw IndependentExportRowSpoolStorage.Denied();
        var name="";
        while(col>0){col--;name=(char)('A'+col%26)+name;col/=26;}
        return name+N(row);
    }
    private sealed record Plan(IndependentSpooledDataset Data,IndependentTableDesign? Table,CompiledTableLayout? Header,
        int[] Ordinals,string[] Labels,double[] Widths);
    private sealed record SheetInfo(int Id,string Name,int PrintRows);
    private sealed record IndexRow(string Dataset,string Sheet,string Kind,long Rows,long Preview,string Scope);

    // Every XML byte (including tags and package metadata) consumes one shared
    // budget before it is written to the compressed entry.
    private sealed class Budget(long max)
    {
        private long used;
        public void Charge(int count)
        {
            if(count<0||count>max-used)throw IndependentExportRowSpoolStorage.Denied();
            used+=count;
        }
    }
    private sealed class BudgetStream(Stream inner,Budget budget,Action check):Stream
    {
        public override bool CanRead=>false;
        public override bool CanSeek=>false;
        public override bool CanWrite=>true;
        public override long Length=>throw new NotSupportedException();
        public override long Position{get=>throw new NotSupportedException();set=>throw new NotSupportedException();}
        public override void Flush(){check();inner.Flush();}
        public override void Write(byte[] buffer,int offset,int count){check();budget.Charge(count);inner.Write(buffer,offset,count);}
        public override void Write(ReadOnlySpan<byte> buffer){check();budget.Charge(buffer.Length);inner.Write(buffer);}
        public override int Read(byte[] buffer,int offset,int count)=>throw new NotSupportedException();
        public override long Seek(long offset,SeekOrigin origin)=>throw new NotSupportedException();
        public override void SetLength(long value)=>throw new NotSupportedException();
        protected override void Dispose(bool disposing){if(disposing)inner.Dispose();base.Dispose(disposing);}
    }

    private sealed class Sheet:IDisposable
    {
        private readonly Stream stream;
        private readonly XmlWriter x;
        private readonly int width,maxRows;
        private readonly List<string> merges=new();
        public int Rows{get;private set;}
        public Sheet(Stream stream,int width,double[] widths,int frozen,int maxRows)
        {
            this.stream=stream;this.width=width;this.maxRows=maxRows;
            x=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false,true),CloseOutput=false});
            try
            {
                x.WriteStartDocument();Start(x,"worksheet");
                Start(x,"sheetViews");Start(x,"sheetView");Attr(x,"workbookViewId","0");Attr(x,"rightToLeft","1");
                if(frozen>0)
                {
                    Start(x,"pane");Attr(x,"ySplit",N(frozen));Attr(x,"topLeftCell",Address(frozen+1,1));
                    Attr(x,"activePane","bottomLeft");Attr(x,"state","frozen");x.WriteEndElement();
                }
                x.WriteEndElement();x.WriteEndElement();Start(x,"cols");
                for(var i=0;i<width;i++)
                {
                    Start(x,"col");Attr(x,"min",N(i+1));Attr(x,"max",N(i+1));
                    Attr(x,"width",widths[i].ToString("0.##",Inv));Attr(x,"customWidth","1");x.WriteEndElement();
                }
                x.WriteEndElement();Start(x,"sheetData");
            }
            catch{try{x.Dispose();}finally{stream.Dispose();}throw;}
        }
        public void Row(Action<Action<int,string?,int,bool>> cells)
        {
            if(Rows>=maxRows)throw IndependentExportRowSpoolStorage.Denied();
            Rows++;Start(x,"row");Attr(x,"r",N(Rows));
            cells((col,value,style,numeric)=>{
                if(col<1||col>width)throw IndependentExportRowSpoolStorage.Denied();
                Start(x,"c");Attr(x,"r",Address(Rows,col));Attr(x,"s",N(style));
                if(value!=null)IndependentReportExcel.WriteValue(x,value,numeric);
                x.WriteEndElement();
            });
            x.WriteEndElement();
        }
        public void Merge(int row,int col,int rs,int cs)
        {
            if(rs<1||cs<1||col+cs-1>width||row+rs-1>maxRows)throw IndependentExportRowSpoolStorage.Denied();
            if(rs>1||cs>1)merges.Add(Address(row,col)+":"+Address(row+rs-1,col+cs-1));
        }
        public void Complete()
        {
            x.WriteEndElement();
            if(merges.Count>0)
            {
                Start(x,"mergeCells");Attr(x,"count",N(merges.Count));
                foreach(var m in merges){Start(x,"mergeCell");Attr(x,"ref",m);x.WriteEndElement();}
                x.WriteEndElement();
            }
            x.WriteEndElement();x.WriteEndDocument();x.Flush();
        }
        public void Dispose(){try{x.Dispose();}finally{stream.Dispose();}}
    }

    public async Task Render(IndependentSpooledReport snapshot,Stream destination,CancellationToken ct=default)
    {
        IndependentVisualTabularProjection? visual=null;
        void Check()
        {
            ct.ThrowIfCancellationRequested();
            if(!configuration.GetValue<bool>("ReportExport:Jobs:StreamingExcel:Enabled"))
                throw IndependentExportRowSpoolStorage.Denied();
            visual?.Check();
        }
        Check();
        var maxRows=configuration.GetValue("ReportExport:Jobs:StreamingExcel:MaxRowsPerSheet",1048576);
        var maxSheets=configuration.GetValue("ReportExport:Jobs:StreamingExcel:MaxSheets",512);
        var maxBytes=configuration.GetValue("ReportExport:Jobs:StreamingExcel:MaxUncompressedBytes",8_000_000_000L);
        if(snapshot==null||snapshot.Report.ReportGuid==Guid.Empty||snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Dataset.Calculated) is <1 or >8||
            destination==null||!destination.CanWrite||!destination.CanSeek||destination.Position!=0||destination.Length!=0||
            maxRows is <10 or >1048576||maxSheets<(includeIndex?2:1)||maxSheets>4096||maxBytes<1||maxBytes>1_000_000_000_000L)
            throw IndependentExportRowSpoolStorage.Denied();
        var tables=snapshot.Report.Layout?.Tables??Array.Empty<IndependentTableDesign>();
        if(tables.Count>8||tables.Any(t=>t==null||t.Table==null)||
            tables.Select(t=>t.Table.DatasetGuid).Distinct().Count()!=tables.Count||
            tables.Any(t=>!snapshot.Datasets.Any(d=>d.Dataset.DatasetGuid==t.Table.DatasetGuid)))
            throw IndependentExportRowSpoolStorage.Denied();
        var ids=new HashSet<Guid>();var plans=new List<Plan>();
        foreach(var data in snapshot.Datasets)
        {
            var d=data.Dataset;
            if(d.DatasetGuid==Guid.Empty||!ids.Add(d.DatasetGuid)||d.Columns.Count is <1 or >64||
                data.Rows.Columns!=d.Columns.Count||d.Columns.Where((col,i)=>col.Ordinal!=i+1).Any())
                throw IndependentExportRowSpoolStorage.Denied();
            var table=tables.SingleOrDefault(t=>t.Table.DatasetGuid==d.DatasetGuid);
            if(d.Calculated&&table!=null)throw IndependentExportRowSpoolStorage.Denied();
            IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,d.Columns.Count);
            var schema=new IndependentDatasetSchema(d.DatasetGuid,d.Columns);
            var header=table==null?null:ReportTableLayoutContract.Compile(table.Table,schema);
            if(table?.Footer is { } footer)
            {
                if(footer.Scope=="group")
                {
                    if(table.Grouping==null||footer.GroupGuid!=table.Grouping.GroupingGuid)throw IndependentExportRowSpoolStorage.Denied();
                    _=ReportTableGroupingContract.Freeze(header!.Layout,schema,table.Grouping);
                }
                else if(table.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
                _=ReportTableFooterContract.Evaluate(header!.Layout,schema,footer,
                    new TableFooterSnapshot(d.DatasetGuid,footer.Scope,footer.GroupGuid,true,Array.Empty<IReadOnlyList<string?>>()));
            }
            else if(table?.Grouping!=null)throw IndependentExportRowSpoolStorage.Denied();
            var ordinals=header==null?Enumerable.Range(0,d.Columns.Count).ToArray():header.Layout.Columns.Select(c=>c.Field.Ordinal-1).ToArray();
            var labels=header==null?d.Columns.Select(c=>c.Label).ToArray():
                header.HeaderCells.Where(c=>c.ColumnGuid.HasValue).OrderBy(c=>c.Column).Select(c=>c.Label).ToArray();
            var widths=header==null?Enumerable.Repeat(18d,ordinals.Length).ToArray():
                header.Layout.Columns.Select(c=>Math.Clamp((c.Width-5)/7d,4,172)).ToArray();
            plans.Add(new(data,table,header,ordinals,labels,widths));
        }
        visual=new(snapshot,configuration);
        await visual.Prepare(ct);
        var ordered=visual.Ordered().ToArray();
        var budget=new Budget(maxBytes);
        var sheets=new List<SheetInfo>();
        if(includeIndex)sheets.Add(new(1,"فهرست",0));
        var index=new List<IndexRow>();
        using(var zip=new ZipArchive(destination,ZipArchiveMode.Create,true))
        {
            Stream Entry(string name)=>new BudgetStream(zip.CreateEntry(name,CompressionLevel.Fastest).Open(),budget,Check);
            void Part(string name,Action<XmlWriter> emit)
            {
                Check();using var stream=Entry(name);
                using var x=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false,true),CloseOutput=false});
                x.WriteStartDocument();emit(x);x.WriteEndDocument();
            }
            Sheet Open(string name,int width,double[] widths,int frozen,int printRows)
            {
                Check();
                if(sheets.Count>=maxSheets||name.Length>31||sheets.Any(s=>s.Name==name))throw IndependentExportRowSpoolStorage.Denied();
                var info=new SheetInfo(sheets.Count+1,name,printRows);
                sheets.Add(info);
                return new Sheet(Entry($"xl/worksheets/sheet{info.Id}.xml"),width,widths,frozen,maxRows);
            }
            void TextRow(Sheet sheet,IReadOnlyList<string?> values,int style=1)
                =>sheet.Row(cell=>{for(var c=0;c<values.Count;c++)cell(c+1,values[c],style,false);});

            for(var i=0;i<ordered.Length;i++)
            {
                var entry=ordered[i];
                if(entry.Data==null)
                {
                    var matrix=visual.Materialize(entry.Block!,ct);
                    var width=matrix.Rows[0].Length;
                    var widths=Enumerable.Range(0,width).Select(c=>c==0?52d:c==1?35d:20d).ToArray();
                    var step=maxRows-matrix.HeaderRows;
                    var count=matrix.Rows.Count-matrix.HeaderRows;
                    for(var offset=0;offset<Math.Max(1,count);offset+=step)
                    {
                        var name="بلوک "+(i+1).ToString("D2",Inv)+"-"+N(offset/step+1);
                        using var blockSheet=Open(name,width,widths,matrix.HeaderRows,matrix.HeaderRows);
                        for(var r=0;r<matrix.HeaderRows;r++)
                        {
                            var header=r;
                            var values=matrix.Rows[r];
                            if(matrix.Measures>0)
                            {
                                blockSheet.Row(cell=>{
                                    if(header==0)
                                    {
                                        cell(1,values[0],4,false);cell(2,values[1],4,false);
                                        blockSheet.Merge(1,1,2,1);blockSheet.Merge(1,2,2,1);
                                        for(var c=2;c<width;c+=matrix.Measures)
                                        {
                                            cell(c+1,values[c],4,false);
                                            blockSheet.Merge(1,c+1,1,matrix.Measures);
                                        }
                                    }
                                    else for(var c=2;c<width;c++)cell(c+1,values[c],4,false);
                                });
                            }
                            else
                            {
                                TextRow(blockSheet,values,4);
                                if(header==0&&matrix.Kind=="داده نمودار"&&width>1)
                                    blockSheet.Merge(1,1,1,width);
                            }
                        }
                        var rows=matrix.Rows.Skip(matrix.HeaderRows+offset).Take(step).ToArray();
                        foreach(var row in rows)
                        {
                            Check();
                            var isTotal=matrix.Measures>0&&(row[0] is "جمع کل" or "جمع میانی سطر");
                            blockSheet.Row(cell=>{
                                for(var c=0;c<width;c++)
                                    cell(c+1,row[c],isTotal?5:c>=matrix.NumericFrom?3:1,c>=matrix.NumericFrom);
                            });
                        }
                        blockSheet.Complete();
                        index.Add(new(matrix.Label,name,matrix.Kind,rows.Length,0,""));
                    }
                    continue;
                }
                var p=plans.Single(plan=>plan.Data==entry.Data);var data=p.Data;var total=data.Rows.Rows;var preview=Math.Min(100L,total);
                var scope=p.Table?.Footer?.Scope;
                var scopeLabel=IndependentReportCsvArchive.ScopeLabel(scope);
                var headerRows=p.Header?.HeaderRows??1;
                Sheet? sheet=null;int sequence=0;long inSheet=0,seen=0;
                string sheetName="";
                void CloseData()
                {
                    if(sheet==null)return;
                    var current=sheet;sheet=null;
                    try{current.Complete();}
                    finally{current.Dispose();}
                    index.Add(new(data.Dataset.Label,sheetName,entry.Block==null?"داده":IndependentVisualTabularProjection.Kind(entry.Block.Kind),inSheet,preview,scopeLabel));
                }
                void OpenData()
                {
                    sequence++;
                    sheetName=!includeIndex&&ordered.Length==1?(sequence==1?"گزارش":"گزارش "+N(sequence)):
                        "داده "+(i+1).ToString("D2",Inv)+"-"+N(sequence);
                    sheet=Open(sheetName,p.Ordinals.Length,p.Widths,headerRows,p.Header?.Layout.RepeatHeader==true?headerRows:0);
                    inSheet=0;
                    if(p.Header==null)TextRow(sheet,p.Labels,4);
                    else for(var r=0;r<headerRows;r++)
                    {
                        var local=r;
                        sheet.Row(cell=>{
                            foreach(var h in p.Header.HeaderCells.Where(h=>h.Row==local))
                            {
                                cell(h.Column+1,h.Label,4,false);
                                sheet.Merge(local+1,h.Column+1,h.RowSpan,h.ColSpan);
                            }
                        });
                    }
                }
                try
                {
                    OpenData();
                    var delivered=await data.Rows.Replay((row,token)=>{
                        Check();token.ThrowIfCancellationRequested();
                        if(sheet!.Rows==maxRows){CloseData();OpenData();}
                        sheet!.Row(cell=>{
                            for(var c=0;c<p.Ordinals.Length;c++)
                            {
                                var ordinal=p.Ordinals[c];
                                var style=p.Header?.Layout.Columns[c].Alignment switch{"center"=>2,"end"=>3,_=>1};
                                style=IndependentExpressionExportPresentation.ExcelStyle(IndependentExpressionExportPresentation.Tone(data.Dataset.ToneRules,row,ordinal),style);
                                cell(c+1,row[ordinal],style,data.Dataset.Columns[ordinal].SqlType is 48 or 52 or 56 or 106 or 108 or 127 or 60 or 122);
                            }
                        });
                        seen=checked(seen+1);inSheet++;
                        return ValueTask.CompletedTask;
                    },ct);
                    if(seen!=total||delivered!=total)throw IndependentExportRowSpoolStorage.Denied();
                    CloseData();
                }
                finally{sheet?.Dispose();}
                if(p.Table?.Footer is not { } footer)continue;

                // Flat summary sheets avoid an unbounded merge-cell list for
                // high-cardinality groups. Footer values occupy their original
                // starting column; covered columns stay blank.
                var keys=p.Table.Grouping?.KeyColumnGuids;
                var titles=scope=="group"?
                    keys!.SelectMany(k=>new[]{"کلید: "+p.Header!.HeaderCells.Single(h=>h.ColumnGuid==k).Label,"نوع کلید"})
                        .Concat(new[]{"تعداد ردیف گروه","ردیف پابرگ"}).Concat(p.Labels).ToArray():
                    new[]{"محدوده محاسبه","تعداد ردیف مبنا","ردیف پابرگ"}.Concat(p.Labels).ToArray();
                var summaryWidth=titles.Length;
                Sheet? summary=null;sequence=0;long summaryRows=0;string summaryName="";
                void CloseSummary()
                {
                    if(summary==null)return;
                    var current=summary;summary=null;
                    try{current.Complete();}finally{current.Dispose();}
                    index.Add(new(data.Dataset.Label,summaryName,"خلاصه",summaryRows,preview,scopeLabel));
                }
                void OpenSummary()
                {
                    summaryName="خلاصه "+(i+1).ToString("D2",Inv)+"-"+N(++sequence);
                    summary=Open(summaryName,summaryWidth,Enumerable.Repeat(24d,summaryWidth).ToArray(),1,1);
                    summaryRows=0;TextRow(summary,titles,4);
                }
                void FooterRow(string?[] prefix,bool[] numeric,IReadOnlyList<TableFooterValue> cells,int r)
                {
                    Check();
                    if(summary!.Rows==maxRows){CloseSummary();OpenSummary();}
                    summary!.Row(cell=>{
                        for(var c=0;c<prefix.Length;c++)cell(c+1,prefix[c],1,numeric[c]);
                        foreach(var f in cells.Where(f=>f.Row==r).OrderBy(f=>f.Column))
                            cell(prefix.Length+f.Column+1,f.Value,5,f.Kind=="aggregate");
                    });
                    summaryRows++;
                }
                try
                {
                    OpenSummary();
                    if(scope=="group")
                    {
                        long covered=0;
                        await groups.Evaluate(data,p.Table, (g,token)=>{
                            token.ThrowIfCancellationRequested();covered=checked(covered+g.RowCount);
                            if(g.Key.Count!=keys!.Count)throw IndependentExportRowSpoolStorage.Denied();
                            var prefix=g.Key.SelectMany(v=>new string?[]{v,v==null?"NULL":"value"}).Concat(new[]{N(g.RowCount),""}).ToArray();
                            var numeric=new bool[prefix.Length];numeric[^2]=numeric[^1]=true;
                            for(var r=0;r<footer.Rows.Count;r++)
                            {prefix[^1]=N(r+1);FooterRow(prefix,numeric,g.Cells,r);}
                            return ValueTask.CompletedTask;
                        },ct);
                        if(covered!=total)throw IndependentExportRowSpoolStorage.Denied();
                    }
                    else
                    {
                        var result=await data.EvaluateFooter(p.Table,ct);
                        for(var r=0;r<footer.Rows.Count;r++)
                            FooterRow(new[]{scopeLabel,N(scope=="dataset"?total:preview),N(r+1)},new[]{false,true,true},result.Cells,r);
                    }
                    CloseSummary();
                }
                finally{summary?.Dispose();}
            }

            // Index has one row per physical data/summary sheet. It too must
            // respect the intrinsic row limit; its bounded metadata may exceed
            // an artificially small data-sheet test limit, so use Excel's limit.
            if(includeIndex)
            using(var sheet=new Sheet(Entry("xl/worksheets/sheet1.xml"),7,new double[]{35,35,22,18,18,18,52},1,1048576))
            {
                TextRow(sheet,new[]{"گزارش","مجموعه داده","برگه","نوع","ردیف برگه","ردیف نمونه مجموعه","محدوده پابرگ"},4);
                foreach(var row in index)
                    sheet.Row(cell=>{
                        cell(1,snapshot.Report.Name,1,false);cell(2,row.Dataset,1,false);cell(3,row.Sheet,1,false);
                        cell(4,row.Kind,1,false);cell(5,N(row.Rows),3,true);cell(6,N(row.Preview),3,true);cell(7,row.Scope,1,false);
                    });
                sheet.Complete();
            }
            Part("[Content_Types].xml",x=>{
                x.WriteStartElement("Types",Types);
                void Type(string element,string attr,string key,string type)
                {x.WriteStartElement(element,Types);Attr(x,attr,key);Attr(x,"ContentType",type);x.WriteEndElement();}
                Type("Default","Extension","rels","application/vnd.openxmlformats-package.relationships+xml");
                Type("Default","Extension","xml","application/xml");
                Type("Override","PartName","/xl/workbook.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                Type("Override","PartName","/xl/styles.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
                foreach(var s in sheets)Type("Override","PartName",$"/xl/worksheets/sheet{s.Id}.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                x.WriteEndElement();
            });
            void Relationships(string part,Action<Action<string,string,string>> entries)
                =>Part(part,x=>{
                    x.WriteStartElement("Relationships",PackageRel);
                    entries((id,type,target)=>{x.WriteStartElement("Relationship",PackageRel);Attr(x,"Id",id);
                        Attr(x,"Type",Rel+"/"+type);Attr(x,"Target",target);x.WriteEndElement();});
                    x.WriteEndElement();
                });
            Relationships("_rels/.rels",add=>add("rId1","officeDocument","xl/workbook.xml"));
            Relationships("xl/_rels/workbook.xml.rels",add=>{
                foreach(var s in sheets)add("rId"+s.Id,"worksheet",$"worksheets/sheet{s.Id}.xml");
                add("rId"+(sheets.Count+1),"styles","styles.xml");
            });
            Part("xl/workbook.xml",x=>{
                Start(x,"workbook");x.WriteAttributeString("xmlns","r",null,Rel);
                Start(x,"bookViews");Start(x,"workbookView");Attr(x,"activeTab","0");x.WriteEndElement();x.WriteEndElement();
                Start(x,"sheets");
                foreach(var s in sheets)
                {Start(x,"sheet");Attr(x,"name",s.Name);Attr(x,"sheetId",N(s.Id));x.WriteAttributeString("r","id",Rel,"rId"+s.Id);x.WriteEndElement();}
                x.WriteEndElement();
                if(sheets.Any(s=>s.PrintRows>0))
                {
                    Start(x,"definedNames");
                    foreach(var s in sheets.Where(s=>s.PrintRows>0))
                    {Start(x,"definedName");Attr(x,"name","_xlnm.Print_Titles");Attr(x,"localSheetId",N(s.Id-1));
                        x.WriteString("'"+s.Name+"'!$1:$"+N(s.PrintRows));x.WriteEndElement();}
                    x.WriteEndElement();
                }
                x.WriteEndElement();
            });
            Part("xl/styles.xml",IndependentReportExcel.WriteStyles);
        }
        Check();await destination.FlushAsync(ct);Check();destination.Position=0;
    }
}
