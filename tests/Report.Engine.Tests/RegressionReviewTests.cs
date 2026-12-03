using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Report_core.Queries;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class RegressionReviewTests
{
    [Fact]
    public void RestrictedChartDesignerDoesNotRevealOrOverwriteHiddenCharts()
    {
        var visible=Guid.NewGuid();var hidden=Guid.NewGuid();var removed=Guid.NewGuid();
        ChartDefinition Chart(Guid id,string title)=>new(Guid.NewGuid(),title,"kpi",null,new(){id},true,false);
        var a=Chart(visible,"مجاز");var b=Chart(hidden,"محرمانه");var orphan=Chart(removed,"نیازمند اصلاح");
        Assert.Equal(a,Assert.Single(ChartDocument.VisibleDesign(new[]{a,b,orphan},new HashSet<Guid>{visible},1)));
        Assert.Throws<ServiceExeption>(()=>ChartDocument.RequireFullDesign(1));
        Assert.Equal(2,ChartDocument.VisibleDesign(new[]{a,orphan},new HashSet<Guid>{visible},0).Count);
        ChartDocument.RequireFullDesign(0);
    }
    [Fact]
    public void OldDocumentsStillDeserializeAndManualSelectionRemainsRestricted()
    {
        var field=Guid.NewGuid();var column=Guid.NewGuid();var filter=Guid.NewGuid();
        var legacy=OutputColumnDocument.Read("[{\"guid\":\""+column+"\",\"reportFieldGuid\":\""+field+"\",\"mode\":\"raw\",\"label\":\"عنوان\",\"caseDefinition\":null}]")!;
        Assert.Null(legacy[0].Formula);Assert.Null(legacy[0].SortDirection);Assert.Null(legacy[0].AggregateConditions);
        var f=new RuntimeFilter(filter,field,"نوع","select","eq",new(){new("1","اول")});
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),new(){f});
        var bindings=new Dictionary<Guid,FilterBinding>{{field,new("[p].[Kind]",56)}};
        Assert.Contains(" = ",ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(filter,new(){"1"})},new()));
        Assert.Throws<ServiceExeption>(()=>ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(filter,new(){"2"})},new()));
        Assert.Equal("INNER JOIN",DesignerSettingsDocument.JoinKeyword(DesignerSettingsDocument.Mode(DesignerSettingsDocument.Read(null),Guid.NewGuid())));
    }
    [Fact]
    public async Task JoinedConditionalReportKeepsGridChartExportAndLookupConsistent()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        var org=Guid.NewGuid();var other=Guid.NewGuid();
        await con.ExecuteAsync("""
            CREATE TABLE #P(Id int,Dept int,Kind int,Amount int,Active int,OrgLocationGUID uniqueidentifier,IsDeleted bit);
            CREATE TABLE #L(Id int,Kind int,Name nvarchar(50),OrgLocationGUID uniqueidentifier,IsDeleted bit);
            """);
        await con.ExecuteAsync("""
            INSERT #P VALUES(1,1,1,10,1,@org,0),(2,1,1,20,1,@org,0),(3,2,1,30,0,@org,0),
            (4,2,1,40,1,@org,0),(5,3,1,50,1,@org,0),(6,1,1,1000,1,@other,0),(7,1,1,1000,1,@org,1);
            INSERT #L VALUES(1,10,N'A',@org,0),(1,20,N'Wrong',@org,0),(1,10,N'Secret',@other,0),
            (2,10,N'B',@org,0),(3,10,N'Deleted',@org,1);
            """,new{org,other});
        SqlSourceInfo Source(params (string Name,int Type)[] fields)=>new("Table","dbo","test",fields.Select(f=>new SourceColumn{ColumnName=f.Name,SystemTypeId=f.Type}).ToList());
        var root=Source(("Id",56),("Dept",56),("Kind",56),("Amount",56),("Active",56),("OrgLocationGUID",36),("IsDeleted",104));
        var lookup=Source(("Id",56),("Kind",56),("Name",231),("OrgLocationGUID",36),("IsDeleted",104));
        var amount=Guid.NewGuid();var active=Guid.NewGuid();var name=Guid.NewGuid();var dept=Guid.NewGuid();
        var args=new List<DapperParam>();
        var joinJson=JoinConditionSql.Write(new List<JoinCondition>{new("dest","Kind","eq","value",null,null,new(){"10"})});
        var on=SqlSourceMetadata.Predicates(lookup,"l").Concat(JoinConditionSql.Compile(joinJson,root,lookup,"p","l",args));
        var from=" FROM #P p LEFT JOIN #L l ON p.Dept=l.Id AND "+string.Join(" AND ",on);
        var fixedWhere=string.Join(" AND ",SqlSourceMetadata.Predicates(root,"p"));
        var filterId=Guid.NewGuid();
        var doc=new FilterDocument(new(Guid.NewGuid(),"group","and",null,null,null,new()),new(){new(filterId,dept,"واحد","multi","in",new(),name)});
        var bindings=new Dictionary<Guid,FilterBinding>{{dept,new("[p].[Dept]",56)},{name,new("[l].[Name]",231)},{amount,new("[p].[Amount]",56)},{active,new("[p].[Active]",56)}};
        var runtime=ReportFilterSql.Compile(doc,bindings,new[]{new RuntimeValue(filterId,new(){"1","2"})},args);
        var defs=new[]{new OutputColumnDefinition(Guid.NewGuid(),name,"group","واحد",null,SortDirection:"asc",SortPriority:2),
            new OutputColumnDefinition(Guid.NewGuid(),amount,"formula","مجموع فعال",null,SortDirection:"desc",SortPriority:1,AggregateConditions:new(){new("gt",new(){"0"})},Formula:new("sumWhere",null,new(){new(active,"eq",new(){"1"})}))};
        var columns=new[]{ReportOutputSql.Build("l","Name","department","واحد",231,new("group",null,null),args),
            ReportFormulaSql.Build(defs[1],"total","مجموع فعال",id=>bindings[id],args)};
        var parts=ReportOutputSql.Compose(columns);var rules=ReportResultRules.Compile(defs,columns,args);
        var sql="SELECT "+parts.Select+from+" WHERE "+fixedWhere+" AND "+runtime+" "+parts.GroupBy+" "+rules.Having;
        var parameters=new DynamicParameters();foreach(var a in args)parameters.Add(a.Name,a.Value);parameters.Add("CurrentOrgLocationGUID",org);
        parameters.Add("reportOffset",0);parameters.Add("reportPageSize",25);parameters.Add("exportLimit",100);
        var config=new[]{new TableConfig{Name="department",PersianName="واحد",OutputGuid=defs[0].Guid},new TableConfig{Name="total",PersianName="مجموع فعال",OutputGuid=defs[1].Guid,IsNumeric=true}};
        using(var batch=await con.QueryMultipleAsync(ReportPagingSql.BuildBatch(sql,rules.Sort),parameters)){
            Assert.Equal(2,await batch.ReadSingleAsync<int>());
            var grid=(await batch.ReadAsync()).Select(r=>(IDictionary<string,object>)r).ToList();
            Assert.Equal(new[]{"B","A"},grid.Select(r=>(string)r["department"]));Assert.Equal(new[]{40m,30m},grid.Select(r=>Convert.ToDecimal(r["total"])));
        }
        foreach(var query in new[]{ReportExportService.BuildSql(sql,config,sort:rules.Sort),ReportExportService.BuildSql(sql,config,true,rules.Sort),ChartDocument.BuildSql(sql,config,rules.Sort)}){
            var rows=(await con.QueryAsync(query,parameters)).Select(r=>(IDictionary<string,object>)r).ToList();
            Assert.Equal(new[]{"B","A"},rows.Select(r=>(string)r["department"]));Assert.Equal(new[]{40m,30m},rows.Select(r=>Convert.ToDecimal(r["total"])));
        }
        parameters.Add("lookupSearch",(string?)null);parameters.Add("lookupOffset",0);parameters.Add("lookupTake",50);
        var lookupSql=ReportLookupSql.Build("SELECT "+ReportLookupSql.Projection(bindings[dept],bindings[name])+from+" WHERE "+fixedWhere);
        var choices=(await con.QueryAsync<FilterOption>(lookupSql,parameters)).ToList();
        Assert.Equal(3,choices.Count);Assert.Contains(choices,c=>c.Value=="1"&&c.Label=="A");Assert.Contains(choices,c=>c.Value=="3"&&c.Label=="3");
        Assert.DoesNotContain(choices,c=>c.Label=="Wrong"||c.Label=="Secret"||c.Label=="Deleted");
    }
}
