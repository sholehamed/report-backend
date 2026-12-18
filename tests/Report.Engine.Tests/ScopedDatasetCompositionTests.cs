using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Domain.Entities;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Report.Engine.Tests;

public class ScopedDatasetCompositionTests
{
    private sealed class Fixture
    {
        public Guid Org {get;}=Guid.NewGuid();
        public Guid Catalog {get;}=Guid.NewGuid();
        public Table Left {get;}
        public Table Right {get;}
        public Field[] LeftFields {get;}
        public Field[] RightFields {get;}
        public Guid L {get;}=Guid.NewGuid();
        public Guid R {get;}=Guid.NewGuid();
        public Fixture(string leftName="Projects",string rightName="LabRows")
        {
            Left=TableFor(leftName);Right=TableFor(rightName);
            LeftFields=Fields(Left);RightFields=Fields(Right);
        }
        private Table TableFor(string name)=>new(){SqlDatabaseGUID=Catalog,Schema="dbo",EnName=name,Name="منبع",KeyName="Id"};
        private static Field[] Fields(Table t)=>new[]{("Id","شناسه"),("ProjectId","پروژه"),("Score","امتیاز"),("Title","عنوان")}
            .Select(f=>new Field{TableGUID=t.GUID,EnName=f.Item1,Name=f.Item2,FieldType="int"}).ToArray();
        public static SqlSourceInfo Physical(Table t)=>new("Table",t.Schema,t.EnName,new[]{
            new SourceColumn{ColumnName="Id",SystemTypeId=56},
            new SourceColumn{ColumnName="ProjectId",SystemTypeId=56},
            new SourceColumn{ColumnName="Score",SystemTypeId=56},
            new SourceColumn{ColumnName="Title",SystemTypeId=231},
            new SourceColumn{ColumnName="OrgLocationGUID",SystemTypeId=36},
            new SourceColumn{ColumnName="IsDeleted",SystemTypeId=104},
            new SourceColumn{ColumnName="Hidden",SystemTypeId=56}});
        public ScopedTableDataset A()=>new(L,Left,Physical(Left),LeftFields,new[]{LeftFields[0].GUID,LeftFields[3].GUID});
        public ScopedQueryDataset B()=>Query(R,Right,RightFields,
            "SELECT ProjectId, COUNT(Score) AS Total FROM dbo."+SqlSourceMetadata.Quote(Right.EnName)+
            " WHERE Score >= @min GROUP BY ProjectId","5",new[]{new CustomQueryOutputLabel(2,"Total","تعداد")});
        public ScopedQueryDataset Query(Guid id,Table t,Field[] fields,string sql,string min,IReadOnlyList<CustomQueryOutputLabel>? labels=null)
            =>new(id,t,Physical(t),fields,new CustomQueryDraft(1,Catalog,"کوئری",sql,
                new[]{new CustomQueryParameter("@min","حداقل","integer",true,"user")},labels),
                new Dictionary<string,string?>{{"@min",min}});
        public DatasetColumnRef ARef(int n)=>new(L,n);
        public DatasetColumnRef BRef(int n)=>new(R,n);
        public DatasetJoinKey[] Keys()=>new[]{new DatasetJoinKey(ARef(1),BRef(1))};
        public DatasetColumnRef[] Projection()=>new[]{ARef(2),BRef(2),ARef(1)};
        public ScopedDatasetPlan Compile(ScopedDatasetInput? a=null,ScopedDatasetInput? b=null,string kind="left",
            IReadOnlyList<DatasetJoinKey>? keys=null,IReadOnlyList<DatasetColumnRef>? projection=null)
            =>ScopedDatasetComposition.Compile(a??A(),b??B(),kind,keys??Keys(),projection??Projection(),Org);
    }

    [Fact]
    public void RebuildsBothSourcesAndPreservesOrderedSemanticOutput()
    {
        var f=new Fixture();var plan=f.Compile();
        Assert.Contains("LEFT JOIN",plan.Sql);
        Assert.DoesNotContain("TOP",plan.Sql);
        Assert.Contains("[q].[OrgLocationGUID] = @source0Org",plan.Sql);
        Assert.Contains("[q].[OrgLocationGUID] = @source1Org",plan.Sql);
        Assert.Equal(2,plan.Sql.Split("[q].[IsDeleted] = 0").Length-1);
        Assert.Contains("COUNT([q].[Score])",plan.Sql);
        Assert.Contains("[s0].[field1] = [s1].[ProjectId]",plan.Sql);
        Assert.Equal(f.Org,plan.Parameters.Get<Guid>("source0Org"));
        Assert.Equal(f.Org,plan.Parameters.Get<Guid>("source1Org"));
        Assert.Equal(5L,plan.Parameters.Get<long>("source1Param0"));
        Assert.Equal("@source0Org uniqueidentifier, @source1Org uniqueidentifier, @source1Param0 bigint",plan.ParameterDeclarations);
        Assert.Equal(new[]{"عنوان","تعداد","شناسه"},plan.Outputs.Select(x=>x.Label));
        Assert.Equal(f.Projection(),plan.Outputs.Select(x=>x.Source).ToArray());
        Assert.Contains("[s0].[field2] AS [c1]",plan.Sql);
    }

    [Fact]
    public void RejectsUnknownSourceOrdinalDuplicateKeysAndInvalidJoinMode()
    {
        var f=new Fixture();
        Assert.Throws<ServiceExeption>(()=>f.Compile(kind:"full"));
        Assert.Throws<ServiceExeption>(()=>f.Compile(keys:Array.Empty<DatasetJoinKey>()));
        Assert.Throws<ServiceExeption>(()=>f.Compile(keys:new[]{f.Keys()[0],f.Keys()[0]}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(keys:new[]{new DatasetJoinKey(f.BRef(1),f.ARef(1))}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(projection:new[]{f.ARef(0)}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(projection:new[]{f.BRef(3)}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(projection:new[]{new DatasetColumnRef(Guid.NewGuid(),1)}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(projection:new[]{f.ARef(1),f.ARef(1)}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(b:f.B() with{InstanceGuid=f.L}));
    }

    [Fact]
    public void DeniesIncompatibleTypesUnregisteredFieldsViewsCrossCatalogAndMissingScope()
    {
        var f=new Fixture();
        Assert.Throws<ServiceExeption>(()=>f.Compile(keys:new[]{new DatasetJoinKey(f.ARef(2),f.BRef(1))}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(a:f.A() with{FieldGuids=new[]{Guid.NewGuid()}}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(a:f.A() with{Allowed=f.LeftFields.Skip(1).ToArray()}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(b:f.B() with{Allowed=f.RightFields.Where(x=>x.EnName!="Score").ToArray()}));
        Assert.Throws<ServiceExeption>(()=>f.Compile(b:f.B() with{Physical=Fixture.Physical(f.Right) with{ObjectType="View"}}));
        f.Right.EnableOrgLocationFilter=true;f.Right.OrgLocationColumn="Missing";
        Assert.Throws<ServiceExeption>(()=>f.Compile());
        f.Right.EnableOrgLocationFilter=null;f.Right.OrgLocationColumn=null;
        f.Right.SqlDatabaseGUID=Guid.NewGuid();
        Assert.Throws<ServiceExeption>(()=>f.Compile());
    }

    [Fact]
    public void ComposesUnscopedAndScopedSourcesWithoutDanglingWhereOrParameterSeparators()
    {
        var f=new Fixture();
        f.Left.EnableOrgLocationFilter=false;f.Left.EnableSoftDeleteFilter=false;
        var mixed=f.Compile();
        Assert.DoesNotContain("@source0Org",mixed.Sql);
        Assert.Contains("@source1Org",mixed.Sql);
        Assert.Equal("@source1Org uniqueidentifier, @source1Param0 bigint",mixed.ParameterDeclarations);
        f.Right.EnableOrgLocationFilter=false;f.Right.EnableSoftDeleteFilter=false;
        var right=f.B();
        right=right with{Draft=right.Draft with{Sql="SELECT ProjectId, COUNT(Score) AS Total FROM dbo.LabRows GROUP BY ProjectId",Parameters=Array.Empty<CustomQueryParameter>()},Values=new Dictionary<string,string?>()};
        var unscoped=f.Compile(b:right);
        Assert.Empty(unscoped.ParameterDeclarations);Assert.Empty(unscoped.Parameters.ParameterNames);
        Assert.DoesNotContain(" WHERE ",unscoped.Sql);
        Assert.Contains(" GROUP BY ",unscoped.Sql);
        Assert.Contains("LEFT JOIN",unscoped.Sql);
    }

    [Fact]
    public void TwoQueryInstancesKeepParameterNamesIndependent()
    {
        var f=new Fixture();
        var a=f.Query(f.L,f.Left,f.LeftFields,"SELECT Id, Score FROM dbo.Projects WHERE Score >= @min","2");
        var b=f.Query(f.R,f.Right,f.RightFields,"SELECT ProjectId, Score FROM dbo.LabRows WHERE Score >= @min","9");
        var plan=f.Compile(a,b,"inner");
        Assert.Equal(2L,plan.Parameters.Get<long>("source0Param0"));
        Assert.Equal(9L,plan.Parameters.Get<long>("source1Param0"));
        Assert.Contains("@source0Param0 bigint",plan.ParameterDeclarations);
        Assert.Contains("@source1Param0 bigint",plan.ParameterDeclarations);
        Assert.DoesNotContain("@min",plan.Sql);
        Assert.Equal(new[]{"ستون 1","ستون 2","ستون 3"},plan.Outputs.Select(x=>x.Label));
    }

    [Fact]
    public async Task JoinsCompleteScopedSourcesAndPreservesLeftRowsOnRealSqlServer()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var suffix=Guid.NewGuid().ToString("N");
        var f=new Fixture("Rpt32L_"+suffix,"Rpt32R_"+suffix);
        var left=SqlSourceMetadata.Quote(f.Left.EnName);var right=SqlSourceMetadata.Quote(f.Right.EnName);
        await using var con=new SqlConnection(cs);await con.OpenAsync();
        try
        {
            foreach(var name in new[]{left,right})
                await con.ExecuteAsync("CREATE TABLE dbo."+name+"(Id int NOT NULL, ProjectId int NOT NULL, Score int NULL, Title nvarchar(50), OrgLocationGUID uniqueidentifier NOT NULL, IsDeleted bit NOT NULL, Hidden int NULL)");
            await con.ExecuteAsync("DECLARE @i int=1; WHILE @i<=105 BEGIN INSERT dbo."+left+" VALUES(@i,@i,@i,N'Project',@org,0,9); SET @i=@i+1; END; INSERT dbo."+left+" VALUES(900,900,900,N'Other',@other,0,9),(901,901,901,N'Deleted',@org,1,9);",new{org=f.Org,other=Guid.NewGuid()});
            await con.ExecuteAsync("INSERT dbo."+right+" VALUES(1,105,5,N'A',@org,0,9),(2,105,9,N'B',@org,0,9),(3,105,NULL,N'C',@org,0,9),(4,105,99,N'Other',@other,0,9),(5,105,99,N'Deleted',@org,1,9),(6,104,1,N'Low',@org,0,9),(7,900,99,N'No parent',@org,0,9);",new{org=f.Org,other=Guid.NewGuid()});
            var plan=f.Compile();
            var rows=(await con.QueryAsync(plan.Sql,plan.Parameters)).Select(r=>(IDictionary<string,object>)r).ToArray();
            Assert.Equal(105,rows.Length);
            var matched=Assert.Single(rows.Where(r=>(int)r["c3"]==105));
            Assert.Equal(2,matched["c2"]);
            Assert.All(rows.Where(r=>(int)r["c3"]!=105),r=>Assert.Null(r["c2"]));
            var inner=f.Compile(kind:"inner");
            Assert.Equal(105,Assert.Single((await con.QueryAsync(inner.Sql,inner.Parameters)).Select(r=>(IDictionary<string,object>)r))["c3"]);
            var a=f.Query(f.L,f.Left,f.LeftFields,"SELECT Id, Score FROM dbo."+left+" WHERE Score >= @min","104");
            var b=f.Query(f.R,f.Right,f.RightFields,"SELECT ProjectId, Score FROM dbo."+right+" WHERE Score >= @min","9");
            var joined=f.Compile(a,b,"inner");
            var row=Assert.Single((await con.QueryAsync(joined.Sql,joined.Parameters)).Select(r=>(IDictionary<string,object>)r));
            Assert.Equal(105,row["c1"]);Assert.Equal(9,row["c2"]);Assert.Equal(105,row["c3"]);
        }
        finally
        {
            await con.ExecuteAsync("DROP TABLE IF EXISTS dbo."+right+"; DROP TABLE IF EXISTS dbo."+left+";");
        }
    }
}
