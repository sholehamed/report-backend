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

    internal static byte[] RenderLegacy(IndependentSavedPivotPreview saved,CancellationToken ct=default)
        =>Render(saved,IndependentPivotMatrix.VisitLegacy,ct);

    private static byte[] Render(IndependentSavedPivotPreview saved,
        Action<IndependentSavedPivotPreview,Action<string?[]>,CancellationToken> visit,CancellationToken ct)
    {
        ct.ThrowIfCancellationRequested();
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
""");
            Part("xl/styles.xml",IndependentReportExcel.WriteStyles);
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
                Start("pane");Attr("ySplit","2");Attr("topLeftCell","A3");Attr("activePane","bottomLeft");Attr("state","frozen");End();
                End();End();
                var merges=new List<string>();
                var number=0;
                visit(saved,values=>{
                    var row=++number;
                    var width=values.Length;
                    var measures=saved.Result.Measures.Count;
                    if(row==1)
                    {
                        Start("cols");
                        void Col(int min,int max,string size){Start("col");Attr("min",min.ToString(Inv));Attr("max",max.ToString(Inv));Attr("width",size);Attr("customWidth","1");End();}
                        Col(1,1,"22");Col(2,2,"45");Col(3,width,"20");End();
                        Start("sheetData");
                        merges.Add("A1:A2");merges.Add("B1:B2");
                    }
                    Start("row");Attr("r",row.ToString(Inv));
                    if(row==1)
                    {
                        Cell(row,1,values[0],4,false);Cell(row,2,values[1],4,false);
                        for(var i=2;i<width;i+=measures)
                        {
                            Cell(row,i+1,values[i],4,false);
                            if(measures>1)merges.Add(Address(row,i+1)+":"+Address(row,i+measures));
                        }
                    }
                    else
                    {
                        var summary=row==saved.Result.Rows.Count+3||row>2&&values[0]=="جمع میانی سطر";
                        for(var i=row==2?2:0;i<width;i++)
                            Cell(row,i+1,values[i],row==2?4:summary?5:i<2?1:3,row>2&&i>=2);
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
}
