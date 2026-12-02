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
        var compiled="SELECT n AS rowId, n*2 AS value FROM (SELECT TOP (1200) ROW_NUMBER() OVER(ORDER BY (SELECT NULL)) n FROM sys.all_objects a CROSS JOIN sys.all_objects b) q WHERE n<=@max";
        var sql=ReportExportService.BuildSql(compiled,columns);
        var rows=(await con.QueryAsync(sql,new{max=600,exportLimit=50001})).ToList();
        Assert.Equal(600,rows.Count);
        var first=(IDictionary<string,object>)rows[0];
        Assert.Equal(new[]{"value","rowId"},first.Keys.ToArray());
        Assert.All(rows,r=>Assert.True(Convert.ToInt64(((IDictionary<string,object>)r)["rowId"])<=600));
        Assert.Equal(11,(await con.QueryAsync(sql,new{max=600,exportLimit=11})).Count());
    }
    [Fact]
    public void LimitsBoundBothRowsAndCells()
    {
        Assert.Equal(50000,ReportExportService.RowLimit("csv",2));Assert.Equal(2000,ReportExportService.RowLimit("xlsx",500));
        Assert.Equal(100,ReportExportService.RowLimit("pdf",100));
    }
}
