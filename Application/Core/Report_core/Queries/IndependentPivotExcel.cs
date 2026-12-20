using System.Globalization;
using System.IO.Compression;
using System.Text;
using System.Xml;
using Application.Common.Exceptions;

namespace Application.Core.Report_core.Queries;

// Native macro-free workbook for the server-owned pivot matrix. No formulas
// are written: all totals are the engine's exact results, not Excel sums.
public static class IndependentPivotExcel
{
    private const string Ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
    private static readonly CultureInfo Inv=CultureInfo.InvariantCulture;
    private static ServiceExeption Denied()=>new("ساخت فایل اکسل جدول متقاطع امکان‌پذیر نیست یا از محدودیت مجاز عبور کرده است.");
    private static string Address(int row,int col)
    {
        if(row<1||col<1||col>16384)throw Denied();
        var name="";
        while(col>0){col--;name=(char)('A'+col%26)+name;col/=26;}
        return name+row.ToString(Inv);
    }
    public static byte[] Render(IndependentSavedPivotPreview saved,CancellationToken ct=default)
        =>Render(saved,IndependentPivotMatrix.Visit,ct);

    internal static byte[] RenderLegacy(IndependentSavedPivotPreview saved,CancellationToken ct=default,IReadOnlyList<string>? rowHeaders=null,int columnDepth=0,ReportExcelTemplate? template=null,string reportTitle="")
    {
        rowHeaders??=IndependentPivotMatrix.LegacyHeaders(saved);
        return Render(saved,(value,emit,token)=>IndependentPivotMatrix.VisitLegacy(value,emit,rowHeaders,token),ct,rowHeaders.Count,columnDepth,template,reportTitle);
    }

    private static byte[] Render(IndependentSavedPivotPreview saved,
        Action<IndependentSavedPivotPreview,Action<string?[]>,CancellationToken> visit,CancellationToken ct,int legacyAxes=0,int columnDepth=0,ReportExcelTemplate? template=null,string reportTitle="")
    {
        ct.ThrowIfCancellationRequested();
        var legacy=legacyAxes>0;
        var axes=legacy?legacyAxes:2;
        var depth=legacy?(columnDepth>0?columnDepth:saved.Result.Columns.Select(k=>k.Count).DefaultIfEmpty(1).Max()):1;
        if(depth is <1 or >ReportAdvancedPivotContract.MaxDimensions)throw Denied();
        var headerRows=depth+1;
        if(template!=null)template=ReportExcelTemplateContract.Validate(template);
        var offset=template?.ShowTitle==true?1:0;
        var lastHeader=headerRows+offset;
        using var buffer=new MemoryStream();
        long textBytes=0;
        using(var zip=new ZipArchive(buffer,ZipArchiveMode.Create,true))
        {
            void Part(string name,Action<XmlWriter> emit)
            {
                ct.ThrowIfCancellationRequested();
                using var stream=zip.CreateEntry(name,CompressionLevel.Fastest).Open();
                using var x=XmlWriter.Create(stream,new XmlWriterSettings{Encoding=new UTF8Encoding(false,true)});
                x.WriteStartDocument();emit(x);x.WriteEndDocument();
            }
            void Raw(string name,string xml)=>Part(name,x=>System.Xml.Linq.XElement.Parse(xml).WriteTo(x));
            Raw("[Content_Types].xml","""
<Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types">
<Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/>
<Default Extension="xml" ContentType="application/xml"/>
<Override PartName="/xl/workbook.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.sheet.main+xml"/>
<Override PartName="/xl/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.styles+xml"/>
<Override PartName="/xl/worksheets/sheet1.xml" ContentType="application/vnd.openxmlformats-officedocument.spreadsheetml.worksheet+xml"/>
</Types>
""");
            Raw("_rels/.rels","""
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="xl/workbook.xml"/>
</Relationships>
""");
            Raw("xl/_rels/workbook.xml.rels","""
<Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships">
<Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/worksheet" Target="worksheets/sheet1.xml"/>
<Relationship Id="rId2" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/>
</Relationships>
""");
            Raw("xl/workbook.xml","""
<workbook xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main" xmlns:r="http://schemas.openxmlformats.org/officeDocument/2006/relationships">
<bookViews><workbookView activeTab="0"/></bookViews>
<sheets><sheet name="جدول متقاطع" sheetId="1" r:id="rId1"/></sheets>
<definedNames><definedName name="_xlnm.Print_Titles" localSheetId="0">'جدول متقاطع'!$1:$2</definedName></definedNames>
</workbook>
""".Replace("$1:$2","$1:$"+lastHeader.ToString(Inv)));
            if(template!=null)Part("xl/styles.xml",x=>ReportExcelStyles.Create(template).WriteTo(x));
            else Part("xl/styles.xml",legacy?WriteLegacyStyles:IndependentReportExcel.WriteStyles);
            Part("xl/worksheets/sheet1.xml",x=>{
                void Start(string name)=>x.WriteStartElement(name,Ns);
                void Attr(string name,string value)=>x.WriteAttributeString(name,value);
                void End()=>x.WriteEndElement();
                void Cell(int row,int col,string? value,int style,bool numeric)
                {
                    ct.ThrowIfCancellationRequested();
                    Start("c");Attr("r",Address(row,col));Attr("s",style.ToString(Inv));
                    if(value!=null)
                    {
                        textBytes+=Encoding.UTF8.GetByteCount(value)+32L;
                        if(textBytes>24_000_000)throw Denied();
                        IndependentReportExcel.WriteValue(x,value,numeric);
                    }
                    End();
                }
                Start("worksheet");
                Start("sheetViews");Start("sheetView");Attr("workbookViewId","0");Attr("rightToLeft","1");
                if(legacy)Attr("showGridLines","0");
                if(template?.FreezeHeaders!=false)
                {
                    Start("pane");if(legacy)Attr("xSplit",axes.ToString(Inv));Attr("ySplit",lastHeader.ToString(Inv));Attr("topLeftCell",legacy?Address(lastHeader+1,axes+1):"A3");Attr("activePane",legacy?"bottomRight":"bottomLeft");Attr("state","frozen");End();
                }
                End();End();
                if(legacy){Start("sheetFormatPr");Attr("defaultRowHeight",(template==null?22:template.FontSize+11).ToString(Inv));End();}
                var merges=new List<string>();
                var number=0;
                int[][]? bodySpans=null;
                visit(saved,values=>{
                    var sourceRow=++number;
                    var row=(legacy&&sourceRow>2?sourceRow+headerRows-2:sourceRow)+offset;
                    var width=values.Length;
                    var measures=saved.Result.Measures.Count;
                    if(sourceRow==1)
                    {
                        Start("cols");
                        void Col(int min,int max,string size){Start("col");Attr("min",min.ToString(Inv));Attr("max",max.ToString(Inv));Attr("width",size);Attr("customWidth","1");End();}
                        if(legacy){Col(1,axes,template?.AxisWidth.ToString(Inv)??(axes==1?"48":"32"));Col(axes+1,width,template?.ColumnWidth.ToString(Inv)??"20");}
                        else{Col(1,1,"22");Col(2,2,"45");Col(3,width,"20");}End();
                        Start("sheetData");
                        if(offset>0)
                        {
                            Start("row");Attr("r","1");Attr("ht",(template!.FontSize+17).ToString(Inv));Attr("customHeight","1");
                            for(var i=1;i<=width;i++)Cell(1,i,i==1?ReportExcelStyles.ResolveTitle(template,reportTitle):null,ReportExcelStyles.Title,false);
                            End();
                            if(width>1)merges.Add(Address(1,1)+":"+Address(1,width));
                        }
                        for(var i=1;i<=axes;i++)merges.Add(Address(1+offset,i)+":"+Address(lastHeader,i));
                        if(legacy)
                        {
                            var keys=saved.Result.Columns;
                            if(keys.Any(k=>k.Count>depth))throw Denied();
                            var spans=IndependentPivotMatrix.LegacySpans(keys,depth);
                            bodySpans=IndependentPivotMatrix.LegacySpans(saved.Result.Rows.Select(r=>r.Key).ToArray(),axes);
                            for(var level=0;level<headerRows;level++)
                            {
                                var hrow=level+1+offset;
                                Start("row");Attr("r",hrow.ToString(Inv));
                                Attr("ht",(template==null?48:Math.Max(48,template.FontSize*3)).ToString(Inv));Attr("customHeight","1");
                                for(var i=0;i<axes;i++)Cell(hrow,i+1,level==0?values[i]:null,4,false);
                                for(var k=0;k<=keys.Count;k++)
                                {
                                    var col=axes+k*measures+1;
                                    if(level==depth)
                                    {
                                        for(var m=0;m<measures;m++)Cell(hrow,col+m,saved.Result.Measures[m].Label,6,false);
                                        continue;
                                    }
                                    var key=k<keys.Count?keys[k]:null;
                                    if(key==null||key.Count<depth)
                                    {
                                        if(level==0)
                                        {
                                            Cell(hrow,col,key==null?"جمع سطر":"جمع میانی: "+string.Join(" / ",key.Select(IndependentPivotMatrix.LegacyDisplay)),4,false);
                                            if(depth>1||measures>1)merges.Add(Address(hrow,col)+":"+Address(depth+offset,col+measures-1));
                                        }
                                        else Cell(hrow,col,null,4,false);
                                        for(var m=1;m<measures;m++)Cell(hrow,col+m,null,4,false);
                                    }
                                    else
                                    {
                                        var span=spans[k][level];
                                        Cell(hrow,col,span>0?IndependentPivotMatrix.LegacyDisplay(key[level]):null,4,false);
                                        if(span*measures>1)merges.Add(Address(hrow,col)+":"+Address(hrow,col+span*measures-1));
                                        for(var m=1;m<measures;m++)Cell(hrow,col+m,null,4,false);
                                    }
                                }
                                End();
                            }
                            return;
                        }
                    }
                    if(legacy&&sourceRow==2)return;
                    Start("row");Attr("r",row.ToString(Inv));
                    if(legacy){
                        var approxWidth=template==null?(axes==1?42:28):Math.Max(8,template.AxisWidth*11/template.FontSize-4);
                        var lines=template?.WrapText==false?1:values.Take(axes).Max(v=>(v?.Length??0)/approxWidth+1);
                        Attr("ht",Math.Clamp((template==null?18:template.FontSize+7)*lines+6,28,180).ToString(Inv));Attr("customHeight","1");
                    }
                    if(sourceRow==1)
                    {
                        for(var i=0;i<axes;i++)Cell(row,i+1,values[i],4,false);
                        for(var i=axes;i<width;i+=measures)
                        {
                            Cell(row,i+1,values[i],4,false);
                            if(measures>1)merges.Add(Address(row,i+1)+":"+Address(row,i+measures));
                        }
                    }
                    else
                    {
                        var grand=sourceRow==saved.Result.Rows.Count+3;
                        var subtotal=sourceRow>2&&!grand&&(legacy?saved.Result.Rows[sourceRow-3].Key.Count<axes:values[0]=="جمع میانی سطر");
                        for(var i=sourceRow==2?axes:0;i<width;i++){
                            var style=!legacy?(sourceRow==2?4:grand||subtotal?5:i<2?1:3):
                                grand?5:subtotal?7:i>=width-measures?7:template!=null?ReportExcelStyles.Body(template,sourceRow-2,i>=axes):row%2==0?(i<axes?2:8):(i<axes?1:3);
                            var value=values[i];
                            if(legacy&&!grand&&i<axes)
                            {
                                var span=bodySpans![sourceRow-3][i];
                                if(span==0)value=null;
                                else if(span>1)merges.Add(Address(row,i+1)+":"+Address(row+span-1,i+1));
                            }
                            Cell(row,i+1,value,style,sourceRow>2&&i>=axes);
                        }
                    }
                    End();
                },ct);
                End(); // sheetData
                Start("mergeCells");Attr("count",merges.Count.ToString(Inv));
                foreach(var merge in merges){Start("mergeCell");Attr("ref",merge);End();}
                End();End();
            });
        }
        ct.ThrowIfCancellationRequested();
        if(buffer.Length>24_000_000)throw Denied();
        return buffer.ToArray();
    }
    private static void WriteLegacyStyles(XmlWriter x)
    {
        System.Xml.Linq.XElement.Parse("""
<styleSheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main">
<fonts count="3"><font><sz val="11"/><name val="Arial"/><color rgb="FF163238"/></font><font><b/><color rgb="FFFFFFFF"/><sz val="11"/><name val="Arial"/></font><font><b/><color rgb="FF176E69"/><sz val="11"/><name val="Arial"/></font></fonts>
<fills count="6"><fill><patternFill patternType="none"/></fill><fill><patternFill patternType="gray125"/></fill><fill><patternFill patternType="solid"><fgColor rgb="FF176E69"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFE9F3F2"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FFD1E7E4"/></patternFill></fill><fill><patternFill patternType="solid"><fgColor rgb="FF267E78"/></patternFill></fill></fills>
<borders count="1"><border><left style="thin"><color rgb="FFDCE8E7"/></left><right style="thin"><color rgb="FFDCE8E7"/></right><top style="thin"><color rgb="FFDCE8E7"/></top><bottom style="thin"><color rgb="FFDCE8E7"/></bottom><diagonal/></border></borders>
<cellStyleXfs count="1"><xf numFmtId="0" fontId="0" fillId="0" borderId="0"/></cellStyleXfs>
<cellXfs count="9">
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0"/>
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="right" vertical="center" wrapText="1" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="0" fillId="3" borderId="0" xfId="0" applyFill="1" applyAlignment="1"><alignment horizontal="right" vertical="center" wrapText="1" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="0" fillId="0" borderId="0" xfId="0" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>
<xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1" readingOrder="2"/></xf>
<xf numFmtId="0" fontId="1" fillId="2" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1"/></xf>
<xf numFmtId="0" fontId="1" fillId="5" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1"/></xf>
<xf numFmtId="0" fontId="2" fillId="4" borderId="0" xfId="0" applyFont="1" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center" wrapText="1"/></xf>
<xf numFmtId="0" fontId="0" fillId="3" borderId="0" xfId="0" applyFill="1" applyAlignment="1"><alignment horizontal="center" vertical="center"/></xf>
</cellXfs>
<cellStyles count="1"><cellStyle name="Normal" xfId="0" builtinId="0"/></cellStyles>
</styleSheet>
""").WriteTo(x);
    }
}
