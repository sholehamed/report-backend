using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Domain.Entities;
using Dapper;
using Microsoft.Data.SqlClient;
using Xunit;
namespace Report.Engine.Tests;
public class SourceSystemFiltersTests
{
    static SqlSourceInfo Source(params (string Name,int Type)[] fields)=>new("Table","dbo","source",fields.Select(f=>new SourceColumn{ColumnName=f.Name,SystemTypeId=f.Type}).ToList());
    [Fact]
    public void AutomaticModePreservesLegacyAndExplicitSettingsAreIndependent()
    {
        var source=Source(("IsDeleted",104),("IsDelete",104),("OrgLocationGUID",36),("Archived",104),("Location",36));
        var legacy=SqlSourceMetadata.ResolveFilters(source,new Table());
        Assert.Equal(SqlSourceMetadata.Predicates(source,"p"),legacy.Predicates("p"));
        Assert.Equal(new[]{"[p].[IsDeleted] = 0","[p].[OrgLocationGUID] = @CurrentOrgLocationGUID"},legacy.Predicates("p"));
        var custom=new Table{EnableSoftDeleteFilter=true,SoftDeleteColumn="archived",EnableOrgLocationFilter=true,OrgLocationColumn="Location"};
        Assert.Equal(new[]{"[j].[Archived] = 0","[j].[Location] = @CurrentOrgLocationGUID"},SqlSourceMetadata.ResolveFilters(source,custom).Predicates("j"));
        var disabled=SqlSourceMetadata.ResolveFilters(source,new Table{EnableSoftDeleteFilter=false,EnableOrgLocationFilter=false});
        Assert.Empty(disabled.Predicates("p"));Assert.False(disabled.RequiresOrgLocation);Assert.True(legacy.RequiresOrgLocation);
    }
    [Fact]
    public void ExplicitMissingOrWrongTypeFailsClosedAndOldUpdatesPreserveSettings()
    {
        var source=Source(("Archived",104),("Location",36),("Name",231));
        var existing=new Table{EnableSoftDeleteFilter=true,SoftDeleteColumn="Archived",EnableOrgLocationFilter=true,OrgLocationColumn="Location"};
        var automatic=new SourceFilterSettings(null,null,null,null);
        Assert.Equal(SourceFilterSettings.From(existing),SourceFilterSettings.ForUpdate(existing,automatic,false));
        Assert.Equal(automatic,SourceFilterSettings.ForUpdate(existing,automatic,true));
        Assert.Throws<ServiceExeption>(()=>new SourceFilterSettings(true,"Missing",null,null).Resolve(source));
        Assert.Throws<ServiceExeption>(()=>new SourceFilterSettings(null,null,true,"Name").Normalize(source));
        Assert.Throws<ServiceExeption>(()=>new SourceFilterSettings(null,null,true,null).Resolve(source));
        Assert.Equal("Location",new SourceFilterSettings(false,"ignored",true,"location").Normalize(source).OrgLocationColumn);
        Assert.Null(new SourceFilterSettings(false,"ignored",null,"ignored").Normalize(source).SoftDeleteColumn);
        Assert.Empty(automatic.Resolve(Source(("Id",56))).Predicates("p"));
    }
    [Fact]
    public async Task CustomColumnsKeepRootAndOptionalJoinScoped()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs)){Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;}
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        await con.ExecuteAsync("CREATE TABLE #P(Id int,LookupId int,Location uniqueidentifier,Archived bit); CREATE TABLE #L(Id int,Unit uniqueidentifier,Removed bit,Title nvarchar(20));");
        var org=Guid.NewGuid();var other=Guid.NewGuid();
        await con.ExecuteAsync("INSERT #P VALUES(1,1,@org,0),(2,2,@org,0),(3,3,@other,0),(4,1,@org,1); INSERT #L VALUES(1,@org,0,N'Allowed'),(1,@other,0,N'Secret'),(2,@org,1,N'Deleted');",new{org,other});
        var root=new SourceFilterSettings(true,"Archived",true,"Location").Resolve(Source(("Archived",104),("Location",36)));
        var joined=new SourceFilterSettings(true,"Removed",true,"Unit").Resolve(Source(("Removed",104),("Unit",36)));
        var sql="SELECT p.Id AS Person,l.Title FROM #P p LEFT JOIN #L l ON p.LookupId=l.Id AND "+string.Join(" AND ",joined.Predicates("l"))+" WHERE "+string.Join(" AND ",root.Predicates("p"))+" ORDER BY p.Id";
        var rows=(await con.QueryAsync<(int Person,string? Title)>(sql,new{CurrentOrgLocationGUID=org})).ToList();
        Assert.Equal(2,rows.Count);Assert.Equal((1,"Allowed"),rows[0]);Assert.Equal(2,rows[1].Person);Assert.Null(rows[1].Title);
    }
}
