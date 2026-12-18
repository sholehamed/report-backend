using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Domain.Entities;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class ScopedCustomQueryCompilerTests
{
    private sealed class Fixture
    {
        public Guid Org {get;}=Guid.NewGuid();
        public Table Table {get;}=new(){SqlDatabaseGUID=Guid.NewGuid(),Schema="dbo",EnName="LabRows",Name="آزمایش",KeyName="Id"};
        public SqlSourceInfo Physical {get;}
        public Field[] Grants {get;}
        public Fixture()
        {
            Physical=new("Table","dbo","LabRows",new[]{
                new SourceColumn{ColumnName="Id",SystemTypeId=56},
                new SourceColumn{ColumnName="Category",SystemTypeId=231},
                new SourceColumn{ColumnName="Score",SystemTypeId=56},
                new SourceColumn{ColumnName="Secret",SystemTypeId=56},
                new SourceColumn{ColumnName="OrgLocationGUID",SystemTypeId=36},
                new SourceColumn{ColumnName="IsDeleted",SystemTypeId=104}});
            Grants=new[]{"Id","Category","Score"}.Select(n=>new Field{TableGUID=Table.GUID,EnName=n,Name=n,FieldType="int"}).ToArray();
        }
        public CustomQueryDraft Draft(string sql,params CustomQueryParameter[] parameters)
            =>new(1,Table.SqlDatabaseGUID,"گزارش",sql,parameters);
        public ScopedQueryPlan Compile(CustomQueryDraft draft,IReadOnlyDictionary<string,string?>? values=null)
            =>ScopedCustomQueryCompiler.Compile(draft,Table,Physical,Grants,Org,values??new Dictionary<string,string?>());
    }
    private static CustomQueryParameter P(string name,string type="integer",bool required=true,string source="user")
        =>new(name,"پارامتر",type,required,source);

    [Fact]
    public void VerifiedProjectionUsesBaseTableAndIntersectsGrants()
    {
        var f=new Fixture();
        var view=new Table{SqlDatabaseGUID=f.Table.SqlDatabaseGUID,Schema="dbo",EnName="LabView",Name="نما",KeyName="Id"};
        var viewPhysical=new SqlSourceInfo("View","dbo","LabView",f.Physical.Columns.Where(c=>c.ColumnName!="Secret").ToArray());
        var viewGrants=new[]{"Id","Category","Score"}.Select(n=>new Field{TableGUID=view.GUID,EnName=n,Name=n,FieldType="int"}).ToArray();
        var draft=f.Draft("SELECT Category, COUNT(Score) AS Total FROM dbo.LabView WHERE Id >= @min GROUP BY Category",P("@min"));
        var values=new Dictionary<string,string?>{{"@min","5"}};
        ScopedQueryPlan Compile(IReadOnlyCollection<Field> baseGrants)=>ScopedCustomQueryCompiler.CompileProjectionView(
            draft,view,viewPhysical,viewGrants,f.Table,f.Physical,baseGrants,f.Org,values);
        var plan=Compile(f.Grants);
        Assert.Contains("FROM [dbo].[LabRows] AS [q]",plan.Sql);
        Assert.DoesNotContain("LabView",plan.Sql);
        Assert.Contains("[q].[OrgLocationGUID] = @CurrentOrgLocationGUID",plan.Sql);
        Assert.Contains("[q].[IsDeleted] = 0",plan.Sql);
        Assert.Equal(f.Org,plan.Parameters.Get<Guid>("CurrentOrgLocationGUID"));
        Assert.Equal(5L,plan.Parameters.Get<long>("queryParam0"));
        // Unproven views stay prohibited on the normal compiler entry point.
        Assert.Throws<ServiceExeption>(()=>ScopedCustomQueryCompiler.Compile(draft,view,viewPhysical,viewGrants,f.Org,values));
        foreach(var name in new[]{"Category","Score","Id"})
            Assert.Throws<ServiceExeption>(()=>Compile(f.Grants.Where(g=>g.EnName!=name).ToArray()));
        view.EnableOrgLocationFilter=false;
        Assert.Throws<ServiceExeption>(()=>Compile(f.Grants));
    }

    [Fact]
    public void RebuildsSqlAndBindsTypedValuesWithoutForwardingInput()
    {
        var f=new Fixture();
        var draft=f.Draft("SELECT Category, COUNT(Score) AS Total FROM dbo.LabRows WHERE Score >= @min AND Category = @category GROUP BY Category; -- raw marker",
            P("@min"),P("@category","text")) with{OutputLabels=new[]{new CustomQueryOutputLabel(2,"Total","تعداد")}};
        var payload="x'; SELECT 1; --";
        var plan=f.Compile(draft,new Dictionary<string,string?>{{"@min","5"},{"@category",payload}});
        Assert.DoesNotContain("raw marker",plan.Sql);Assert.DoesNotContain(payload,plan.Sql);
        Assert.Contains("[q].[OrgLocationGUID] = @CurrentOrgLocationGUID",plan.Sql);
        Assert.Contains("[q].[IsDeleted] = 0",plan.Sql);
        Assert.Contains("COUNT([q].[Score]) AS [Total]",plan.Sql);
        Assert.Contains("GROUP BY [q].[Category]",plan.Sql);
        Assert.Equal(f.Org,plan.Parameters.Get<Guid>("CurrentOrgLocationGUID"));
        Assert.Equal(5L,plan.Parameters.Get<long>("queryParam0"));
        Assert.Equal(payload,plan.Parameters.Get<string>("queryParam1"));
        Assert.Equal("تعداد",plan.Outputs[1].Label);
    }

    [Fact]
    public void CompilesTrafficLogQueryWithSsmsParenthesizedWhere()
    {
        var registered=new Table{SqlDatabaseGUID=Guid.NewGuid(),Schema="dbo",EnName="RFD_tblTrafficLog",Name="Traffic log",KeyName="TrafficLogID",
            EnableOrgLocationFilter=false,EnableSoftDeleteFilter=false};
        var names=new[]{"TrafficLogID","CardID","RecordTime","ReceiveTime","InOut","ControllerID","PersonelID","PersonStatus"};
        var physical=new SqlSourceInfo("Table","dbo",registered.EnName,names.Select(n=>new SourceColumn{ColumnName=n,SystemTypeId=n is "RecordTime" or "ReceiveTime"?61:56}).ToArray());
        var granted=names.Select(n=>new Field{TableGUID=registered.GUID,EnName=n,Name=n,FieldType=n is "RecordTime" or "ReceiveTime"?"datetime":"int"}).ToArray();
        var draft=new CustomQueryDraft(1,registered.SqlDatabaseGUID,"گزارش",
            "SELECT TrafficLogID, CardID, RecordTime, ReceiveTime, InOut, ControllerID, PersonelID, PersonStatus FROM dbo.RFD_tblTrafficLog WHERE (PersonelID = @personelId)",
            new[]{P("@personelId")});
        var plan=ScopedCustomQueryCompiler.Compile(draft,registered,physical,granted,Guid.NewGuid(),new Dictionary<string,string?>{{"@personelId","7"}});
        Assert.Equal(names,plan.Outputs.Select(o=>o.Name));
        Assert.Contains("WHERE ([q].[PersonelID] = @queryParam0)",plan.Sql);
        Assert.Equal("@queryParam0 bigint",plan.ParameterDeclarations);
        Assert.Equal(7L,plan.Parameters.Get<long>("queryParam0"));
    }

    [Theory]
    [InlineData("(Id = @p) AND (Score >= @p)")]
    [InlineData("((Id = @p) AND ((Score >= @p)))")]
    [InlineData("(Id = @p AND Score >= @p)")]
    public void ParenthesizedAndGroupsCompileLikeTheirFlatForm(string where)
    {
        var f=new Fixture();var values=new Dictionary<string,string?>{{"@p","7"}};
        var flat=f.Compile(f.Draft("SELECT Id FROM dbo.LabRows WHERE Id = @p AND Score >= @p",P("@p")),values);
        var grouped=f.Compile(f.Draft("SELECT Id FROM dbo.LabRows WHERE "+where,P("@p")),values);
        Assert.Equal(flat.Sql,grouped.Sql);Assert.Equal(flat.ParameterDeclarations,grouped.ParameterDeclarations);
        Assert.Equal(7L,grouped.Parameters.Get<long>("queryParam0"));
        Assert.Equal(f.Org,grouped.Parameters.Get<Guid>("CurrentOrgLocationGUID"));
    }

    [Fact]
    public void RejectsExcessivePredicateNesting()
    {
        var f=new Fixture();var draft=f.Draft("SELECT Id FROM dbo.LabRows WHERE "+new string('(',33)+"Id = @p"+new string(')',33),P("@p"));
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft,new Dictionary<string,string?>{{"@p","7"}}));
    }

    [Theory]
    [InlineData("SELECT Secret FROM dbo.LabRows")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE Secret = @p")]
    [InlineData("SELECT COUNT(Secret) AS N FROM dbo.LabRows")]
    [InlineData("SELECT COUNT(Id) AS N FROM dbo.LabRows GROUP BY Secret")]
    [InlineData("SELECT * FROM dbo.LabRows")]
    [InlineData("SELECT Id FROM dbo.LabRows ORDER BY Id")]
    [InlineData("SELECT Id FROM dbo.LabRows WITH (NOLOCK)")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE Id = 1")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE Id = @p OR Score = @p")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = @p OR Score = @p)")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = @p) OR (Score = @p)")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE NOT (Id = @p)")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE ((Secret = @p))")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = 1)")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = @p); DELETE FROM dbo.LabRows")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = @p")]
    [InlineData("SELECT Id FROM dbo.LabRows WHERE (Id = @p))")]
    [InlineData("SELECT Id FROM dbo.Other")]
    [InlineData("SELECT Id FROM dbo.LabRows UNION ALL SELECT Id FROM dbo.LabRows")]
    [InlineData("SELECT Id FROM dbo.LabRows; DELETE FROM dbo.LabRows")]
    [InlineData("WITH c AS (SELECT Id FROM dbo.LabRows) SELECT Id FROM c")]
    public void DeniesUnpermittedFieldsAndUnsupportedShapes(string sql)
    {
        var f=new Fixture();
        var hasParameter=sql.Contains("@p",StringComparison.Ordinal);
        var draft=f.Draft(sql,hasParameter?new[]{P("@p")}:Array.Empty<CustomQueryParameter>());
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft,hasParameter?new Dictionary<string,string?>{{"@p","1"}}:null));
    }

    [Fact]
    public void DeniesMissingScopeAndIncorrectParameters()
    {
        var f=new Fixture();var draft=f.Draft("SELECT Id FROM dbo.LabRows WHERE Score = @p",P("@p"));
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft));
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft,new Dictionary<string,string?>{{"@p","1; SELECT 1"}}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft,new Dictionary<string,string?>{{"@p","1"},{"@extra","2"}}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft with{Parameters=new[]{P("@p","text")}},new Dictionary<string,string?>{{"@p","1"}}));
        var system=f.Draft("SELECT Id FROM dbo.LabRows WHERE Score = @p",P("@p",source:"system"));
        Assert.Throws<ServiceExeption>(()=>f.Compile(system));
        f.Table.EnableOrgLocationFilter=true;f.Table.OrgLocationColumn="Missing";
        Assert.Throws<ServiceExeption>(()=>f.Compile(draft,new Dictionary<string,string?>{{"@p","1"}}));
        f.Table.EnableOrgLocationFilter=null;f.Table.OrgLocationColumn=null;
        Assert.Throws<ServiceExeption>(()=>ScopedCustomQueryCompiler.Compile(draft,f.Table,f.Physical with{ObjectType="View"},f.Grants,f.Org,new Dictionary<string,string?>{{"@p","1"}}));
        Assert.Throws<ServiceExeption>(()=>ScopedCustomQueryCompiler.Compile(draft,f.Table,f.Physical,f.Grants,Guid.Empty,new Dictionary<string,string?>{{"@p","1"}}));
    }

    [Theory]
    [InlineData(false,false)]
    [InlineData(true,false)]
    [InlineData(false,true)]
    [InlineData(true,true)]
    public void ExplicitOptOutAllowsAbsentColumnsAndOnlyAppliesRemainingPolicies(bool orgOff,bool deleteOff)
    {
        var f=new Fixture();
        f.Table.EnableOrgLocationFilter=orgOff?false:null;
        f.Table.EnableSoftDeleteFilter=deleteOff?false:null;
        var physical=f.Physical with{Columns=f.Physical.Columns.Where(c=>
            !(orgOff&&c.ColumnName=="OrgLocationGUID")&&!(deleteOff&&c.ColumnName=="IsDeleted")).ToArray()};
        var draft=f.Draft("SELECT Id FROM dbo.LabRows");
        var plan=ScopedCustomQueryCompiler.Compile(draft,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>());
        Assert.Equal(!orgOff,plan.Sql.Contains("[q].[OrgLocationGUID] = @CurrentOrgLocationGUID"));
        Assert.Equal(!deleteOff,plan.Sql.Contains("[q].[IsDeleted] = 0"));
        Assert.Equal(!orgOff||!deleteOff,plan.Sql.Contains(" WHERE "));
        Assert.Equal(!orgOff,plan.Parameters.ParameterNames.Contains("CurrentOrgLocationGUID"));
        Assert.Equal(orgOff?"":"@CurrentOrgLocationGUID uniqueidentifier",plan.ParameterDeclarations);
        var filtered=f.Draft("SELECT Id FROM dbo.LabRows WHERE Id = @p",P("@p"));
        var withParameter=ScopedCustomQueryCompiler.Compile(filtered,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>{{"@p","7"}});
        Assert.Contains(" WHERE ",withParameter.Sql);Assert.Contains("[q].[Id] = @queryParam0",withParameter.Sql);
        if(orgOff){f.Table.EnableOrgLocationFilter=null;Assert.Throws<ServiceExeption>(()=>ScopedCustomQueryCompiler.Compile(draft,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>()));f.Table.EnableOrgLocationFilter=false;}
        if(deleteOff){f.Table.EnableSoftDeleteFilter=null;Assert.Throws<ServiceExeption>(()=>ScopedCustomQueryCompiler.Compile(draft,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>()));}
    }

    [Fact]
    public async Task GeneratedAggregateAppliesOrganizationAndDeletionBeforeCounting()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");
            return;
        }
        var f=new Fixture();
        var table="Rpt31D_"+Guid.NewGuid().ToString("N");
        f.Table.EnName=table;
        var physical=f.Physical with{Name=table};
        await using var connection=new SqlConnection(cs);
        await connection.OpenAsync();
        var quoted=SqlSourceMetadata.Quote(table);
        try
        {
            await connection.ExecuteAsync("CREATE TABLE dbo."+quoted+"(Id int, Category nvarchar(50), Score int NULL, Secret int, OrgLocationGUID uniqueidentifier, IsDeleted bit)");
            await connection.ExecuteAsync("INSERT dbo."+quoted+" VALUES (1,N'A',5,10,@org,0),(2,N'A',9,20,@org,0),(3,N'A',NULL,30,@org,0),(4,N'A',99,40,@other,0),(5,N'A',99,50,@org,1),(6,N'B',1,60,@org,0)",
                new{org=f.Org,other=Guid.NewGuid()});
            var draft=f.Draft("SELECT Category, COUNT(Score) AS Total FROM dbo."+quoted+" WHERE ((Score >= @min)) GROUP BY Category",P("@min"));
            var plan=ScopedCustomQueryCompiler.Compile(draft,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>{{"@min","5"}});
            var row=Assert.Single(await connection.QueryAsync(plan.Sql,plan.Parameters));
            var values=(IDictionary<string,object>)row;
            Assert.Equal("A",values["Category"]);Assert.Equal(2,values["Total"]);
            var countDraft=f.Draft("SELECT COUNT(Score) AS Total FROM dbo."+quoted);
            var countPlan=ScopedCustomQueryCompiler.Compile(countDraft,f.Table,physical,f.Grants,f.Org,new Dictionary<string,string?>());
            Assert.Equal(3,await connection.QuerySingleAsync<int>(countPlan.Sql,countPlan.Parameters));
        }
        finally{await connection.ExecuteAsync("DROP TABLE IF EXISTS dbo."+quoted);}
    }
}
