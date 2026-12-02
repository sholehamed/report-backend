using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class OutputColumnsTests
{
    [Fact]
    public void CaseAndRepeatedSourceRoundTripWithIndependentIds()
    {
        var source=Guid.NewGuid();var first=Guid.NewGuid();var second=Guid.NewGuid();
        var columns=new List<OutputColumnDefinition>{
            new(first,source,"group","وضعیت",new(new[]{new CaseBranch("eq","1","فعال")},"سایر")),
            new(second,source,"countDistinct","تعداد",null)
        };
        var json=OutputColumnDocument.Write(columns);
        Assert.Contains("\"caseDefinition\"",json);
        var restored=OutputColumnDocument.Read(json)!;
        Assert.Equal(first,restored[0].Guid);Assert.Equal(source,restored[1].ReportFieldGuid);
        Assert.Equal("فعال",restored[0].CaseDefinition!.Branches[0].Then);
        Assert.Equal("سایر",restored[0].CaseDefinition!.Else);
        Assert.Equal(json,OutputColumnDocument.Write(restored));
        Assert.Null(OutputColumnDocument.Read(null));
        Assert.Empty(OutputColumnDocument.Read("[]")!);
        OutputColumnDocument.Validate(restored);
        Assert.Throws<ServiceExeption>(()=>OutputColumnDocument.Validate(new[]{columns[0],columns[0]}));
        Assert.NotEqual(OutputColumnDocument.Alias(first),OutputColumnDocument.Alias(second));
    }
    [Fact]
    public async Task ExecutesMultipleIndependentOutputsFromSameSource()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #Rows(Dept nvarchar(10),Employee int,Salary int); INSERT #Rows VALUES(N'A',1,10),(N'A',1,30),(N'A',NULL,20),(N'B',2,9);");
        var args=new List<DapperParam>();
        var cols=new[]{
            ReportOutputSql.Build("e","Dept","dept","Unit",231,new("group",null,null),args),
            ReportOutputSql.Build("e","Employee","employees","Employees",56,new("countDistinct",null,null),args),
            ReportOutputSql.Build("e","Employee","rows","Rows",56,new("countRows",null,null),args),
            ReportOutputSql.Build("e","Salary","total","Total",56,new("sum",null,null),args),
            ReportOutputSql.Build("e","Salary","average","Average",56,new("avg",null,null),args)};
        var sql=ReportOutputSql.Compose(cols);
        args.Add(new("reportOffset",0));args.Add(new("reportPageSize",25));
        var (count,rows)=await new DapperRepository(con).GetReportPageAsync(ReportPagingSql.BuildBatch("SELECT "+sql.Select+" FROM #Rows e "+sql.GroupBy),args,default);
        Assert.Equal(2,count);
        var a=rows.Select(r=>(IDictionary<string,object>)r).Single(r=>(string)r["dept"]=="A");
        Assert.Equal(1L,Convert.ToInt64(a["employees"]));Assert.Equal(3L,Convert.ToInt64(a["rows"]));
        Assert.Equal(60m,Convert.ToDecimal(a["total"]));Assert.Equal(20m,Convert.ToDecimal(a["average"]));
    }
}
