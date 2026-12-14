using Application.Core.Report_core.Queries;
using System.IO.Compression;
using System.Text;
using System.Xml.Linq;
using Xunit;
using Dapper;
using Microsoft.Data.SqlClient;
namespace Report.Engine.Tests;
public class ReportExportTests
{
    [Fact]
    public void CsvPreservesUnicodeAndEscapesFormulaAndQuotes()
    {
        var file=ReportExportWriter.Csv(new[]{"عنوان","عدد"},new[]{new object?[]{"=1+1",-3},new object?[]{"الف,\"ب\"",0},new object?[]{"  @SUM(A1)",null}});
        Assert.Equal(new byte[]{239,187,191},file.Take(3).ToArray());
        var content=Encoding.UTF8.GetString(file);
        Assert.Contains("\"'=1+1\",\"-3\"",content);Assert.Contains("\"الف,\"\"ب\"\"\",\"0\"",content);
        Assert.Contains("\"'  @SUM(A1)\",\"\"",content);
    }
    [Fact]
    public void ExcelKeepsTextAndNumbersDistinctAndRtl()
    {
        using var zip=new ZipArchive(new MemoryStream(ReportExportWriter.Excel(new[]{"عنوان","تعداد","کد"},new[]{new object?[]{"=1+1",0,123456789012345678L},new object?[]{"فارسی",null,"001"}})),ZipArchiveMode.Read);
        Assert.NotNull(zip.GetEntry("[Content_Types].xml"));
        using var reader=zip.GetEntry("xl/worksheets/sheet1.xml")!.Open();
        var xml=XDocument.Load(reader);XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var cells=xml.Descendants(ns+"c").ToDictionary(c=>(string)c.Attribute("r")!);
        Assert.Equal("inlineStr",(string?)cells["A2"].Attribute("t"));Assert.Equal("=1+1",cells["A2"].Value);
        Assert.Equal("0",cells["B2"].Value);Assert.Null(cells["B2"].Attribute("t"));
        Assert.Equal("inlineStr",(string?)cells["C2"].Attribute("t"));Assert.Equal("123456789012345678",cells["C2"].Value);
        Assert.Equal("001",cells["C3"].Value);Assert.Empty(xml.Descendants(ns+"f"));
        Assert.Equal("1",(string?)xml.Descendants(ns+"sheetView").Single().Attribute("rightToLeft"));
    }
    [Fact]
    public async Task ExportSqlUsesFullFilteredResultAndCompilerColumnOrder()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        var columns=new[]{new TableConfig{Name="value",PersianName="Value"},new TableConfig{Name="rowId",PersianName="Id"}};
        // Generate fixture rows without reading shared system catalogs while parallel SQL tests create/drop objects.
        // Keep 1..1200 deterministic and preserve the original export assertions.
        const string digits="(VALUES (0),(1),(2),(3),(4),(5),(6),(7),(8),(9))";
        var compiled=$"SELECT n AS rowId, n*2 AS value FROM (SELECT 1+a.d+10*b.d+100*c.d+1000*e.d AS n FROM {digits} a(d) CROSS JOIN {digits} b(d) CROSS JOIN {digits} c(d) CROSS JOIN (VALUES (0),(1)) e(d)) q WHERE n<=1200 AND n<=@max";
        var sql=ReportExportService.BuildSql(compiled,columns);
        var rows=(await con.QueryAsync(sql,new{max=600,exportLimit=50001})).ToList();
        Assert.Equal(600,rows.Count);
        var first=(IDictionary<string,object>)rows[0];
        Assert.Equal(new[]{"value","rowId"},first.Keys.ToArray());
        Assert.All(rows,r=>Assert.True(Convert.ToInt64(((IDictionary<string,object>)r)["rowId"])<=600));
        Assert.Equal(600,(await con.QueryAsync(sql,new{max=600,exportLimit=11})).Count());
        Assert.Equal(11,(await con.QueryAsync(ReportExportService.BuildSql(compiled,columns,true),new{max=600,exportLimit=11})).Count());
    }
    [Fact]
    public async Task ExcelSplitsSheetsWithoutDroppingRows()
    {
        async IAsyncEnumerable<object?[]> Rows()
        {
            await Task.CompletedTask;
            for(var i=1;i<=5;i++)yield return new object?[]{i};
        }
        using var stream=new MemoryStream();
        await ReportExportWriter.ExcelToAsync(stream,new[]{"Number"},Rows(),maxDataRows:2);
        stream.Position=0;
        using var zip=new ZipArchive(stream,ZipArchiveMode.Read);
        XNamespace ns="http://schemas.openxmlformats.org/spreadsheetml/2006/main";
        var values=new List<string>();
        for(var i=1;i<=3;i++)
        {
            using var entry=zip.GetEntry($"xl/worksheets/sheet{i}.xml")!.Open();
            var xml=XDocument.Load(entry);
            values.AddRange(xml.Descendants(ns+"v").Select(v=>v.Value));
        }
        Assert.Equal(new[]{"1","2","3","4","5"},values);
    }
    [Fact]
    public void LimitsBoundBothRowsAndCells()
    {
        Assert.Equal(int.MaxValue,ReportExportService.RowLimit("csv",2));Assert.Equal(int.MaxValue,ReportExportService.RowLimit("xlsx",500));
        Assert.Equal(100,ReportExportService.RowLimit("pdf",100));
    }
}
