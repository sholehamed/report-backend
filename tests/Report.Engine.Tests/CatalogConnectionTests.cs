using Application.Common.Exceptions;
using Application.Common.Utility.Security;
using Application.Core.Report_core.Queries;
using Application.Core.SqlDatabase_core;
using Application.Repository;
using Domain.Entities;
using Infrastructure.Data;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text.Json;
using Xunit;

namespace Report.Engine.Tests;

public sealed class CatalogConnectionTests
{
    private sealed class Env:IHostEnvironment
    {
        public string EnvironmentName{get;set;}="Development";
        public string ApplicationName{get;set;}="CatalogTest";
        public string ContentRootPath{get;set;}="";
        public IFileProvider ContentRootFileProvider{get;set;}=new NullFileProvider();
    }

    [Fact]
    public async Task DisabledFeatureUsesExactlyExistingConfigWithoutDatabaseOrIdentity()
    {
        var catalog=Guid.NewGuid();
        var legacy=$"Report:CustomQueryConnections:{catalog:D}:ConnectionString";
        var config=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{[legacy]="original-secret"}).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,config,new Env());
        Assert.Equal("original-secret",await resolver.Resolve(catalog,"existing",default));
        var access=new CatalogConnectionAdministration(null!,resolver,config,new Env(),null!,null!,null!);
        Assert.Equal(new CatalogConnectionAccess(false,false,false),access.Access());
        Assert.DoesNotContain("private-password",new CatalogConnectionInput("localhost",1433,"reader","private-password").ToString());
    }

    [Theory]
    [InlineData(".")]
    [InlineData("(LOCAL)")]
    [InlineData(@".\SQLEXPRESS")]
    [InlineData(@"sql.example\REPORTS")]
    [InlineData("localhost")]
    [InlineData("sql.example,1444")]
    [InlineData("tcp:SQL.example,1444")]
    [InlineData("np:localhost")]
    [InlineData(@"np:\\sql.example\pipe\sql\query")]
    public void DataSourcePreservesExactlyTheEnteredAddress(string server)
    {
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Report:CatalogConnections:AllowedHosts:0"]=".",
            ["Report:CatalogConnections:AllowedHosts:1"]="sql.example"
        }).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,cfg,new Env());
        var row=new CatalogQueryConnection{CatalogGuid=Guid.NewGuid(),DatabaseName="Sample",Server=resolver.InputAddress(server,null),Port=1433,Username="sa"};
        var cs=new SqlConnectionStringBuilder(resolver.Build(row,"private-password"));
        Assert.Equal(server,cs.DataSource);
        Assert.Equal("Sample",cs.InitialCatalog);
        Assert.Equal("sa",cs.UserID);
        Assert.Equal(ApplicationIntent.ReadOnly,cs.ApplicationIntent);
        Assert.False(cs.TrustServerCertificate);
    }

    [Theory]
    [InlineData(@"other.example\REPORTS")]
    [InlineData(@".\instance\other")]
    [InlineData(@".\")]
    [InlineData("tcp:localhost,99999")]
    [InlineData("localhost;Database=master")]
    [InlineData(@"np:\\other.example\pipe\sql\query")]
    public void AddressSyntaxCannotBypassHostValidation(string server)
    {
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["ConnectionStrings:ReportSqlServer"]="Server=.\\SQLEXPRESS;Database=metadata;Integrated Security=true"
        }).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,cfg,new Env());
        Assert.Equal(".",resolver.ValidateHost("."));
        Assert.Throws<ServiceExeption>(()=>resolver.InputAddress(server,null));
    }

    [Fact]
    public void LegacyPasswordAndTcpAddressRemainReadableAndNewFormatIsAuthenticated()
    {
        var key=RandomNumberGenerator.GetBytes(32);
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Report:CatalogConnections:AllowedHosts:0"]="localhost",
            ["Report:CatalogConnections:EncryptionKey"]=Convert.ToBase64String(key)
        }).Build();
        var resolver=new CatalogQueryConnectionResolver(null!,cfg,new Env());
        var row=new CatalogQueryConnection{CatalogGuid=Guid.NewGuid(),DatabaseName="Sample",Server="localhost",Port=1444,Username="reader"};
        var nonce=RandomNumberGenerator.GetBytes(12);var tag=new byte[16];var plain=System.Text.Encoding.UTF8.GetBytes("example-password");var cipher=new byte[plain.Length];
        using(var aes=new AesGcm(key,tag.Length))aes.Encrypt(nonce,plain,cipher,tag,JsonSerializer.SerializeToUtf8Bytes(
            new object[]{row.CatalogGuid,row.DatabaseName,row.Server,row.Port,row.Username,row.TrustServerCertificate}));
        row.ProtectedPassword="v1:"+Convert.ToBase64String(nonce.Concat(tag).Concat(cipher).ToArray());
        Assert.Equal("example-password",resolver.Unprotect(row));
        Assert.Equal("tcp:localhost,1444",new SqlConnectionStringBuilder(resolver.Build(row,resolver.Unprotect(row))).DataSource);
        Assert.Equal("localhost,1444",resolver.InputAddress("localhost",1444));
        row.Server="localhost";row.ProtectedPassword=resolver.Protect(row,"example-password");
        Assert.StartsWith("v2:",row.ProtectedPassword);
        Assert.Equal("localhost",new SqlConnectionStringBuilder(resolver.Build(row,resolver.Unprotect(row))).DataSource);
        row.ProtectedPassword="v1:"+row.ProtectedPassword[3..];
        Assert.Throws<ServiceExeption>(()=>resolver.Unprotect(row));
    }

    [Fact]
    public async Task StoredCredentialIsEncryptedScopedTestedAndUsedByActualPreview()
    {
        var cs=Environment.GetEnvironmentVariable("REPORT_TEST_SQL");
        if(string.IsNullOrWhiteSpace(cs))
        {
            Assert.False(Environment.GetEnvironmentVariable("CI")=="true");return;
        }
        var suffix=Guid.NewGuid().ToString("N");
        var database="Rpt46Catalog_"+suffix;
        var login="rpt46_reader_"+suffix;
        var password="Rpt46!aA9_"+Guid.NewGuid().ToString("N");
        var admin=new SqlConnectionStringBuilder(cs){InitialCatalog=database,Pooling=false};
        var master=new SqlConnectionStringBuilder(cs){InitialCatalog="master",Pooling=false};
        var host=admin.DataSource.StartsWith("tcp:",StringComparison.OrdinalIgnoreCase)?admin.DataSource[4..]:admin.DataSource;
        var parts=host.Split(',');
        host=parts[0];
        var port=parts.Length==2?int.Parse(parts[1]):1433;
        var user=Guid.NewGuid();var role=Guid.NewGuid();var org=Guid.NewGuid();
        var cfg=new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string,string?>{
            ["Report:CatalogConnections:Enabled"]="false",
            ["Report:CatalogConnections:EncryptionKey"]=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)),
            ["ConnectionStrings:ReportSqlServer"]=admin.ConnectionString,
            ["Report:LocalIdentity:Enabled"]="true",
            ["Report:EnableCustomQueryMetadata"]="true",["Report:EnableCustomQueryPreview"]="true"
        }).Build();
        var env=new Env();var context=new DefaultHttpContext();
        context.Connection.RemoteIpAddress=IPAddress.Loopback;context.Connection.LocalIpAddress=IPAddress.Loopback;
        var accessor=new HttpContextAccessor{HttpContext=context};
        var auth=new AuthService(accessor);
        var external=new ExternalService(accessor,env,cfg);
        var options=new DbContextOptionsBuilder<ApplicationDbContext>().UseSqlServer(admin.ConnectionString).Options;
        await using var masterConnection=new SqlConnection(master.ConnectionString);
        await masterConnection.OpenAsync();
        await using var db=new ApplicationDbContext(options,auth);
        var loginCreated=false;
        try
        {
            await db.Database.EnsureCreatedAsync();
            var catalog=new SqlDatabase{FaName="Test",EnName=database,CreatedByIP="",LastModifiedByIP=""};
            db.Add(catalog);await db.SaveChangesAsync();
            var resolver=new CatalogQueryConnectionResolver(db,cfg,env);
            var administration=new CatalogConnectionAdministration(db,resolver,cfg,env,external,auth,accessor);
            var legacy=$"Report:CustomQueryConnections:{catalog.GUID:D}:ConnectionString";
            cfg[legacy]="legacy-configuration";
            await using var source=new SqlConnection(admin.ConnectionString);await source.OpenAsync();
            await Execute(source,"DROP TABLE dbo.CatalogQueryConnection;");
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
            var upgrade=await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory,"RPT-46-catalog-query-connections.sql"));
            await Execute(source,upgrade);await Execute(source,upgrade);
            cfg["Report:CatalogConnections:Enabled"]="true";
            Assert.False(administration.Access().CanManage);
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
            new LocalDevelopmentIdentity(user,role,org).Attach(context);
            context.User=new ClaimsPrincipal(new ClaimsIdentity(new[]{new Claim("Id",user.ToString())},"LocalTest"));
            Assert.True(administration.Access().CanManage);
            cfg["Report:CatalogConnections:AdminRoles:0"]=Guid.NewGuid().ToString();
            Assert.False(administration.Access().CanManage);
            cfg["Report:CatalogConnections:AdminRoles:0"]=role.ToString();
            Assert.True(administration.Access().CanManage);

            await Execute(masterConnection,$"CREATE LOGIN [{login}] WITH PASSWORD='{password}', CHECK_POLICY=OFF, CHECK_EXPIRATION=OFF;");
            loginCreated=true;
            await Execute(source,$"CREATE USER [{login}] FOR LOGIN [{login}]; CREATE TABLE dbo.Lab46Rows(Id int NOT NULL,OrgLocationGUID uniqueidentifier NOT NULL,IsDeleted bit NOT NULL); GRANT SELECT ON OBJECT::dbo.Lab46Rows TO [{login}]; INSERT dbo.Lab46Rows VALUES(7,'{org:D}',0),(8,NEWID(),0),(9,'{org:D}',1);");
            var input=new CatalogConnectionInput(host,port,login,password,true);
            Assert.Equal("configuration",(await administration.Read(catalog.GUID,default)).Mode);
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,input with{Server="not-an-approved-host.invalid"},default));
            Assert.True((await administration.Test(catalog.GUID,input,default)).Success);
            Assert.False(await db.CatalogQueryConnection.AnyAsync());
            var saved=await administration.Save(catalog.GUID,input,default);
            Assert.Equal("stored",saved.Mode);
            Assert.NotNull(saved.Version);
            Assert.DoesNotContain(password,JsonSerializer.Serialize(saved));
            var stored=await db.CatalogQueryConnection.AsNoTracking().SingleAsync();
            Assert.StartsWith("v2:",stored.ProtectedPassword);
            Assert.DoesNotContain(password,stored.ProtectedPassword);
            Assert.Equal(user,stored.UpdatedBy);
            Assert.Equal(login,new SqlConnectionStringBuilder((await resolver.Resolve(catalog.GUID,database,default))!).UserID);
            await Assert.ThrowsAsync<ServiceExeption>(()=>resolver.Resolve(catalog.GUID,"other-database",default));
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Save(catalog.GUID,input,default));
            var retained=input with{Password=null,ExpectedVersion=saved.Version};
            Assert.True((await administration.Test(catalog.GUID,retained,default)).Success);
            await Assert.ThrowsAsync<ServiceExeption>(()=>administration.Test(catalog.GUID,retained with{Username="other"},default));

            // Current report preview uses the database-backed read-only login.
            var table=new Table{SqlDatabaseGUID=catalog.GUID,EnName="Lab46Rows",Schema="dbo",Name="Sample",KeyName="Id"};
            var fields=new[]{new Field{TableGUID=table.GUID,Name="Id",EnName="Id",FieldType="int"}};
            var draft=new CustomQueryDraft(1,catalog.GUID,"Sample","SELECT Id FROM dbo.Lab46Rows",Array.Empty<CustomQueryParameter>(),new[]{new CustomQueryOutputLabel(1,"Id","شناسه")});
            var verifier=new CustomQueryMetadataVerifier(cfg,resolver);
            var preview=await verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default);
            Assert.Equal("7",Assert.Single(preview.Rows)[0]);

            // Real SQL tables with explicitly absent system columns need no fake columns.
            await Execute(source,$"CREATE TABLE dbo.Lab49Plain(Id int NOT NULL); INSERT dbo.Lab49Plain VALUES(7),(8); GRANT SELECT ON OBJECT::dbo.Lab49Plain TO [{login}]; CREATE TABLE dbo.Lab49Deleted(Id int NOT NULL,IsDelete bit NOT NULL); INSERT dbo.Lab49Deleted VALUES(7,0),(8,1); GRANT SELECT ON OBJECT::dbo.Lab49Deleted TO [{login}]; CREATE TABLE dbo.Lab49Org(Id int NOT NULL,OrgLocationGUID uniqueidentifier NOT NULL); INSERT dbo.Lab49Org VALUES(7,'{org:D}'),(8,NEWID()); GRANT SELECT ON OBJECT::dbo.Lab49Org TO [{login}];");
            foreach(var (name,orgOff,deleteOff,count) in new[]{("Lab49Plain",true,true,2),("Lab49Deleted",true,false,1),("Lab49Org",false,true,1)})
            {
                var registered=new Table{SqlDatabaseGUID=catalog.GUID,EnName=name,Schema="dbo",Name=name,KeyName="Id",
                    EnableOrgLocationFilter=orgOff?false:null,EnableSoftDeleteFilter=deleteOff?false:null};
                var field=new Field{TableGUID=registered.GUID,Name="Id",EnName="Id",FieldType="int"};
                var sourceDraft=draft with{Sql="SELECT Id FROM dbo."+name};
                var result=await verifier.Preview(sourceDraft,database,registered,new[]{field},org,new Dictionary<string,string?>(),default);
                Assert.Equal(count,result.Rows.Count);Assert.Contains(result.Rows,row=>row[0]=="7");
                cfg["Report:EnableParameterTableLookups"]="true";cfg["Report:EnableReportParameterProfiles"]="true";
                var lookup=new ResolvedParameterTableSource(registered,field,new[]{field},database,"integer",org);
                Assert.Equal(count,(await verifier.Options(lookup,1,default)).Options.Count);
                cfg["Report:EnableComposedQueryPreview"]="true";
                var left=new ResolvedCompositionSource(Guid.NewGuid(),registered,new[]{field},null,new[]{field.GUID},new Dictionary<string,string?>());
                var right=new ResolvedCompositionSource(Guid.NewGuid(),table,fields,draft,Array.Empty<Guid>(),new Dictionary<string,string?>());
                var composition=await verifier.PreviewComposition(database,left,right,"inner",new[]{new DatasetJoinKey(new(left.InstanceGuid,1),new(right.InstanceGuid,1))},new[]{new DatasetColumnRef(left.InstanceGuid,1)},org,default);
                Assert.Equal("7",Assert.Single(composition.Rows)[0]);
                if(orgOff&&deleteOff)
                {
                    var unscopedRight=left with{InstanceGuid=Guid.NewGuid()};
                    var unscoped=await verifier.PreviewComposition(database,left,unscopedRight,"inner",new[]{new DatasetJoinKey(new(left.InstanceGuid,1),new(unscopedRight.InstanceGuid,1))},new[]{new DatasetColumnRef(left.InstanceGuid,1)},org,default);
                    Assert.Equal(2,unscoped.Rows.Count);
                }
                await Assert.ThrowsAsync<ServiceExeption>(()=>verifier.Preview(sourceDraft,database,registered,Array.Empty<Field>(),org,new Dictionary<string,string?>(),default));
                if(orgOff)registered.EnableOrgLocationFilter=null;else registered.EnableSoftDeleteFilter=null;
                await Assert.ThrowsAsync<ServiceExeption>(()=>verifier.Preview(sourceDraft,database,registered,new[]{field},org,new Dictionary<string,string?>(),default));
            }

            // The SQL principal may have broader permissions; application scope remains mandatory.
            await Execute(source,$"ALTER ROLE db_datareader ADD MEMBER [{login}];");
            Assert.True((await administration.Test(catalog.GUID,retained,default)).Success);
            Assert.Equal("7",Assert.Single((await verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default)).Rows)[0]);
            await Execute(source,$"ALTER ROLE db_datareader DROP MEMBER [{login}];");
            if(!admin.IntegratedSecurity&&!string.IsNullOrEmpty(admin.UserID)&&!string.IsNullOrEmpty(admin.Password))
            {
                var elevated=input with{Server=admin.DataSource,Port=null,Username=admin.UserID,Password=admin.Password,ExpectedVersion=saved.Version};
                Assert.True((await administration.Test(catalog.GUID,elevated,default)).Success);
                var elevatedSaved=await administration.Save(catalog.GUID,elevated,default);
                Assert.Equal(admin.DataSource,elevatedSaved.DataSource);
                Assert.Equal(admin.UserID,new SqlConnectionStringBuilder((await resolver.Resolve(catalog.GUID,database,default))!).UserID);
                Assert.Equal("7",Assert.Single((await verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default)).Rows)[0]);
                await Assert.ThrowsAsync<ServiceExeption>(()=>verifier.Preview(draft,database,table,Array.Empty<Field>(),org,new Dictionary<string,string?>(),default));
                await Assert.ThrowsAsync<ServiceExeption>(()=>verifier.Preview(draft with{Sql="SELECT Id FROM dbo.Lab46Rows; DELETE FROM dbo.Lab46Rows"},database,table,fields,org,new Dictionary<string,string?>(),default));
                Assert.Equal("7",Assert.Single((await verifier.Preview(draft,database,table,fields,org,new Dictionary<string,string?>(),default)).Rows)[0]);
            }

            // Tampering and wrong keys fail closed; never use the legacy secret.
            cfg["Report:CatalogConnections:EncryptionKey"]=Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
            await Assert.ThrowsAsync<ServiceExeption>(()=>resolver.Resolve(catalog.GUID,database,default));
            cfg["Report:CatalogConnections:Enabled"]="false";
            Assert.Equal("legacy-configuration",await resolver.Resolve(catalog.GUID,database,default));
        }
        finally
        {
            accessor.HttpContext=null;
            await db.Database.CloseConnectionAsync();
            await Execute(masterConnection,$"IF DB_ID(N'{database}') IS NOT NULL BEGIN ALTER DATABASE [{database}] SET SINGLE_USER WITH ROLLBACK IMMEDIATE; DROP DATABASE [{database}]; END;");
            if(loginCreated)await Execute(masterConnection,$"DROP LOGIN [{login}];");
        }
    }

    private static async Task Execute(SqlConnection db,string sql)
    {
        await using var command=new SqlCommand(sql,db){CommandTimeout=120};
        await command.ExecuteNonQueryAsync();
    }
}
