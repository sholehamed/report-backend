using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using System.Xml;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Native, macro-free Open XML workbook. Only consumes a server-owned export snapshot.
public static class IndependentReportExcel
{
    private const string Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private const string Rel="http://schemas.openxmlformats.org/officeDocument/2006/relationships";
    private const string PackageRel="http://schemas.openxmlformats.org/package/2006/relationships";
    private const string Types="http://schemas.openxmlformats.org/package/2006/content-types";
    private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    private static readonly Regex ExactNumber=new(@"\A-?(?:0|[1-9][0-9]*)(?:\.[0-9]+)?\z",RegexOptions.CultureInvariant|RegexOptions.NonBacktracking);
    private static readonly Regex EscapedText=new(@"_x[0-9a-fA-F]{4}_|[\x00-\x08\x0B\x0C\x0D\x0E-\x1F\uFFFE\uFFFF]",RegexOptions.CultureInvariant);
    private static ServiceExeption Denied()=>new("ساخت فایل اکسل گزارش امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");

    public static byte[] Render(IndependentExportSnapshot snapshot,CancellationToken ct=default)
    {
        ct.ThrowIfCancellationRequested();
        if(snapshot==null||snapshot.ReportGuid==Guid.Empty||snapshot.Datasets==null||snapshot.Datasets.Count is <1 or >IndependentExpressionExportPresentation.MaxSections||
            snapshot.Datasets.Count(d=>!d.Calculated) is <1 or >8)throw Denied();
        using var buffer=new MemoryStream();
        long textBytes=0,bodyCells=0;
        var bodyRows=0;
        var names=new[]{"فهرست"}.Concat(Enumerable.Range(1,snapshot.Datasets.Count).Select(i=>"داده "+i.ToString("D2",Inv))).ToArray();
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            void Part(string name,Action<XmlWriter> emit)
            {
                ct.ThrowIfCancellationRequested();
                using var stream=zip.CreateEntry(name,CompressionLevel.Fastest).Open();
                using var x=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false,true),CloseOutput=false});
                x.WriteStartDocument();emit(x);x.WriteEndDocument();
            }
            void Cell(XmlWriter x,int r,int c,string? value,int style,bool numeric=false)
            {
                ct.ThrowIfCancellationRequested();
                Start(x,"c");Attr(x,"r",Address(r,c));Attr(x,"s",style.ToString(Inv));
                if(value!=null)
                {
                    if(value.Length>32767)throw Denied();
                    textBytes+=Encoding.UTF8.GetByteCount(value)+32L;
                    if(textBytes>24_000_000)throw Denied();
                    WriteValue(x,value,numeric);
                }
                x.WriteEndElement();
            }
            void Sheet(string part,int width,IReadOnlyList<double> widths,int frozen,Action<XmlWriter,List<string>> rows)
            {
                Part(part,x=>{
                    Start(x,"worksheet");
                    Start(x,"sheetViews");Start(x,"sheetView");Attr(x,"workbookViewId","0");Attr(x,"rightToLeft","1");
                    if(frozen>0){Start(x,"pane");Attr(x,"ySplit",frozen.ToString(Inv));Attr(x,"topLeftCell",Address(frozen+1,1));Attr(x,"activePane","bottomLeft");Attr(x,"state","frozen");x.WriteEndElement();}
                    x.WriteEndElement();x.WriteEndElement();
                    Start(x,"cols");
                    for(var i=0;i<width;i++){Start(x,"col");Attr(x,"min",(i+1).ToString(Inv));Attr(x,"max",(i+1).ToString(Inv));Attr(x,"width",widths[i].ToString("0.##",Inv));Attr(x,"customWidth","1");x.WriteEndElement();}
                    x.WriteEndElement();
                    var merges=new List<string>();
                    Start(x,"sheetData");rows(x,merges);x.WriteEndElement();
                    if(merges.Count>0)
                    {
                        Start(x,"mergeCells");Attr(x,"count",merges.Count.ToString(Inv));
                        foreach(var m in merges){Start(x,"mergeCell");Attr(x,"ref",m);x.WriteEndElement();}
                        x.WriteEndElement();
                    }
                    x.WriteEndElement();
                });
            }
            Part("[Content_Types].xml",x=>{
                x.WriteStartElement("Types",Types);
                void Type(string element,string attr,string key,string type){x.WriteStartElement(element,Types);Attr(x,attr,key);Attr(x,"ContentType",type);x.WriteEndElement();}
                Type("Default","Extension","rels","application/vnd.openxmlformats-package.relationships+xml");
                Type("Default","Extension","xml","application/xml");
                Type("Override","PartName","/xl/workbook.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml");
                Type("Override","PartName","/xl/styles.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml");
                for(var i=1;i<=names.Length;i++)Type("Override","PartName",$"/xl/worksheets/sheet{i}.xml","application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml");
                x.WriteEndElement();
            });
            void Relationships(string part,Action<Action<string,string,string>> entries)
                =>Part(part,x=>{
                    x.WriteStartElement("Relationships",PackageRel);
                    entries((id,type,target)=>{x.WriteStartElement("Relationship",PackageRel);Attr(x,"Id",id);Attr(x,"Type",Rel+"/"+type);Attr(x,"Target",target);x.WriteEndElement();});
                    x.WriteEndElement();
                });
            Relationships("_rels/.rels",add=>add("rId1","officeDocument","xl/workbook.xml"));
            Relationships("xl/_rels/workbook.xml.rels",add=>{
                for(var i=1;i<=names.Length;i++)add("rId"+i,"worksheet",$"worksheets/sheet{i}.xml");
                add("rId"+(names.Length+1),"styles","styles.xml");
            });
            Part("xl/workbook.xml",x=>{
                Start(x,"workbook");x.WriteAttributeString("xmlns","r",null,Rel);
                Start(x,"bookViews");Start(x,"workbookView");Attr(x,"activeTab","0");x.WriteEndElement();x.WriteEndElement();
                Start(x,"sheets");
                for(var i=0;i<names.Length;i++)
                {
                    Start(x,"sheet");Attr(x,"name",names[i]);Attr(x,"sheetId",(i+1).ToString(Inv));
                    x.WriteAttributeString("r","id",Rel,"rId"+(i+1));x.WriteEndElement();
                }
                x.WriteEndElement();
                if(snapshot.Datasets.Any(d=>d.Table?.Header.Layout.RepeatHeader==true))
                {
                    Start(x,"definedNames");
                    for(var i=0;i<snapshot.Datasets.Count;i++)
                    {
                        var h=snapshot.Datasets[i].Table?.Header;
                        if(h?.Layout.RepeatHeader!=true)continue;
                        Start(x,"definedName");Attr(x,"name","_xlnm.Print_Titles");Attr(x,"localSheetId",(i+1).ToString(Inv));
                        x.WriteString("'"+names[i+1]+"'!$1:$"+h.HeaderRows.ToString(Inv));x.WriteEndElement();
                    }
                    x.WriteEndElement();
                }
                x.WriteEndElement();
            });
            Part("xl/styles.xml",WriteStyles);
            Sheet("xl/worksheets/sheet1.xml",6,new double[]{35,35,18,18,18,52},1,(x,merges)=>{
                string?[] titles={"گزارش","مجموعه داده","برگه","ردیف خروجی","ردیف نمونه","محدوده پابرگ"};
                Row(x,1,()=>{for(var c=0;c<titles.Length;c++)Cell(x,1,c+1,titles[c],4);});
                for(var i=0;i<snapshot.Datasets.Count;i++)
                {
                    var d=snapshot.Datasets[i];var r=i+2;
                    Row(x,r,()=>{
                        Cell(x,r,1,snapshot.Name,1);Cell(x,r,2,d.Label,1);Cell(x,r,3,names[i+1],1);
                        Cell(x,r,4,d.Rows.Count.ToString(Inv),3,true);Cell(x,r,5,d.PreviewSampleRowCount.ToString(Inv),3,true);
                        Cell(x,r,6,Scope(d.Table?.Footer?.Scope),1);
                    });
                }
            });
            for(var i=0;i<snapshot.Datasets.Count;i++)
            {
                var d=snapshot.Datasets[i];var w=d.Columns.Count;var t=d.Table;var h=t?.Header;
                if(w is <1 or >64||d.Rows.Count>10_000||d.PreviewSampleRowCount!=Math.Min(100,d.Rows.Count))throw Denied();
                if(d.Calculated&&t!=null)throw Denied();
                IndependentExpressionExportPresentation.ValidateRules(d.ToneRules,w);
                bodyRows+=d.Rows.Count;bodyCells+=(long)d.Rows.Count*w;
                if(bodyRows>20_000||bodyCells>500_000)throw Denied();
                if(h!=null&&(h.Layout.DatasetGuid!=d.DatasetGuid||h.HeaderRows is <1 or >8||
                    !h.Layout.Columns.Select(c=>c.Field.Ordinal).SequenceEqual(d.Columns.Select(c=>c.Ordinal))))throw Denied();
                var widths=h==null?Enumerable.Repeat(18d,w).ToArray():h.Layout.Columns.Select(c=>Math.Clamp((c.Width-5)/7d,4,172)).ToArray();
                var headerRows=h?.HeaderRows??1;
                Sheet($"xl/worksheets/sheet{i+2}.xml",w,widths,headerRows,(x,merges)=>{
                    void Merge(int row,int col,int rs,int cs)
                    {
                        if(row<1||col<1||rs<1||cs<1||col+cs-1>w)throw Denied();
                        if(rs>1||cs>1)merges.Add(Address(row,col)+":"+Address(row+rs-1,col+cs-1));
                    }
                    for(var r=1;r<=headerRows;r++)
                    {
                        var rr=r;
                        Row(x,rr,()=>{
                            if(h==null){for(var c=0;c<w;c++)Cell(x,rr,c+1,d.Columns[c].Label,4);return;}
                            foreach(var cell in h.HeaderCells.Where(c=>c.Row==rr-1).OrderBy(c=>c.Column))
                            {
                                if(cell.Row+cell.RowSpan>headerRows)throw Denied();
                                Cell(x,rr,cell.Column+1,cell.Label,4);Merge(rr,cell.Column+1,cell.RowSpan,cell.ColSpan);
                            }
                        });
                    }
                    var next=headerRows+1;
                    foreach(var values in d.Rows)
                    {
                        if(values.Count!=w)throw Denied();
                        var r=next++;
                        Row(x,r,()=>{
                            for(var c=0;c<w;c++)
                            {
                                var style=h?.Layout.Columns[c].Alignment switch{"center"=>2,"end"=>3,_=>1};
                                style=IndependentExpressionExportPresentation.ExcelStyle(IndependentExpressionExportPresentation.Tone(d.ToneRules,values,c),style);
                                Cell(x,r,c+1,values[c],style,d.Columns[c].SqlType is 48 or 52 or 56 or 106 or 108 or 127 or 60 or 122);
                            }
                        });
                    }
                    void Heading(string label)
                    {
                        var r=next++;Row(x,r,()=>Cell(x,r,1,label,4));Merge(r,1,1,w);
                    }
                    void Footer(IReadOnlyList<TableFooterValue> cells,int rows)
                    {
                        for(var j=0;j<rows;j++)
                        {
                            var r=next++;var local=j;
                            Row(x,r,()=>{
                                foreach(var cell in cells.Where(c=>c.Row==local).OrderBy(c=>c.Column))
                                {
                                    Cell(x,r,cell.Column+1,cell.Value,5,cell.Kind=="aggregate");Merge(r,cell.Column+1,1,cell.ColSpan);
                                }
                            });
                        }
                    }
                    if(t?.Footer is { } footer)
                    {
                        var rows=footer.Rows.Count;if(rows is <1 or >8)throw Denied();
                        next++;
                        if(footer.Scope=="group")
                        {
                            var keys=t.Grouping?.KeyColumnGuids??throw Denied();
                            if(keys.Count is <1 or >4||t.Groups.Count>256)throw Denied();
                            var labels=keys.Select(k=>h!.HeaderCells.Single(c=>c.ColumnGuid==k).Label).ToArray();
                            Heading(Scope("group"));
                            if(t.Groups.Count==0)Heading("گروهی برای این مجموعه داده وجود ندارد");
                            foreach(var g in t.Groups)
                            {
                                if(g.Key.Count!=keys.Count)throw Denied();
                                Heading("تعداد ردیف گروه: "+g.RowCount.ToString(Inv));
                                for(var k=0;k<keys.Count;k++)
                                    Heading(labels[k]+": "+(g.Key[k]==null?"NULL":g.Key[k]==""?"(متن خالی)":g.Key[k]));
                                Footer(g.Cells,rows);
                            }
                        }
                        else if(footer.Scope is "dataset" or "visibleRows")
                        {
                            Heading(Scope(footer.Scope)+" — "+(footer.Scope=="dataset"?d.Rows.Count:d.PreviewSampleRowCount).ToString(Inv)+" ردیف");
                            Footer(t.Cells,rows);
                        }
                        else throw Denied();
                    }
                });
            }
        }
        ct.ThrowIfCancellationRequested();
        if(buffer.Length>24_000_000)throw Denied();
        return buffer.ToArray();
    }
    // Shared native Open XML value encoding for buffered and private streaming output.
    public static void WriteValue(XmlWriter x,string value,bool numeric)
    {
        if(value.Length>32767)throw Denied();
        if(numeric&&SafeNumber(value))x.WriteElementString("v",Ns,value);
        else
        {
            Attr(x,"t","inlineStr");Start(x,"is");Start(x,"t");
            x.WriteAttributeString("xml","space","http://www.w3.org/XML/1998/namespace","preserve");
            x.WriteString(EscapedText.Replace(value,m=>m.Value.Length==1?
                "_x"+((int)m.Value[0]).ToString("X4",Inv)+"_":"_x005F_"+m.Value[1..]));
            x.WriteEndElement();x.WriteEndElement();
        }
    }

    private static bool SafeNumber(string value)=>value.Length<=32&&ExactNumber.IsMatch(value)&&
        value.Count(c=>c is >= '0' and <= '9')<=15;
    private static string Scope(string? scope)=>scope switch
    {
        "dataset"=>"کل داده مجاز",
        "visibleRows"=>"فقط نمونه پیش‌نمایش (نه کل خروجی)",
        "group"=>"گروه‌های کل داده مجاز",
        null=>"",
        _=>throw Denied()
    };
    private static string Address(int row,int col)
    {
        if(row<1||col<1||col>64)throw Denied();
        var name="";
        while(col>0){col--;name=(char)('A'+col%26)+name;col/=26;}
        return name+row.ToString(Inv);
    }
    private static void Start(XmlWriter x,string name)=>x.WriteStartElement(name,Ns);
    private static void Attr(XmlWriter x,string name,string value)=>x.WriteAttributeString(name,value);
    private static void Row(XmlWriter x,int number,Action cells)
    {Start(x,"row");Attr(x,"r",number.ToString(Inv));cells();x.WriteEndElement();}

    public static void WriteStyles(XmlWriter x)
    {
        // Standard built-in styles plus RTL logical alignment, wrapped header and summary.
        System.Xml.Linq.XElement.Parse("""
<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
<fonts count="6"><font><sz val="11"/><name val="Arial"/></font><font><b/><sz val="11"/><name val="Arial"/></font><font><sz val="11"/><color rgb="FF14532D"/><name val="Arial"/></font><font><sz val="11"/><color rgb="FF78350F"/><name val="Arial"/></font><font><sz val="11"/><color rgb="FF7F1D1D"/><name val="Arial"/></font><font><sz val="11"/><color rgb="FF1E3A8A"/><name val="Arial"/></font></fonts>
<fills count="7"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE1EAF1"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFDCFCE7"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFEF3C7"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFFEE2E2"/><bgColor indexed="64"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFDBEAFE"/><bgColor indexed="64"/></patternFill></fill></fills>
<borders count="1"><border><left/><right/><top/><bottom/><diagonal/></border></borders>
<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
<cellXfs count="10">
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="right" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="center" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="left" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="1" fillId="0" borderId="0" xfId="0" applyFont="1" applyAlignment="1"><alignment horizontal="right" vertical="center" wrapText="1" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="2" fillId="3" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="right" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="3" fillId="4" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="right" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="4" fillId="5" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="right" vertical="center" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="5" fillId="6" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="right" vertical="center" readingOrder="2"/></xf>
</cellXfs>
<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
</styleSheet>
""").WriteTo(x);
    }
}
