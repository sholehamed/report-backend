using System.Globalization;
using Application.Common.Exceptions;
using Application.Core.Report_core.Queries;
using Dapper;
using Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Data;

// A separate, catalog-specific credential is mandatory; the legacy Dapper connection is never used.
public sealed class CustomQueryMetadataVerifier(IConfiguration configuration):ICustomQueryMetadataVerifier
{
    private static ServiceExeption Denied()=>new("اتصال اختصاصی یا متادیتای کوئری معتبر نیست.");
    private const int Timeout=10;

    public async Task<IReadOnlyList<CustomQueryVerifiedColumn>> Verify(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,CancellationToken ct)
        =>(await Run(draft,catalogName,registered,allowed,organization,values,false,ct)).Columns;

    public Task<CustomQueryPreviewData> Preview(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        return Run(draft,catalogName,registered,allowed,organization,values,true,ct);
    }

    private async Task<CustomQueryPreviewData> Run(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,bool preview,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||draft.CatalogGuid!=registered.SqlDatabaseGUID||
            string.IsNullOrWhiteSpace(catalogName))throw Denied();
        try
        {
            var secret=configuration[$"Report:CustomQueryConnections:{draft.CatalogGuid:D}:ConnectionString"];
            if(string.IsNullOrWhiteSpace(secret))throw Denied();
            var options=new SqlConnectionStringBuilder(secret);
            if(options.IntegratedSecurity||string.IsNullOrWhiteSpace(options.UserID)||string.IsNullOrEmpty(options.Password)||
                options.InitialCatalog!=catalogName||string.IsNullOrWhiteSpace(options.DataSource)||
                !string.IsNullOrEmpty(options.AttachDBFilename))throw Denied();
            options.ApplicationIntent=ApplicationIntent.ReadOnly;
            options.ConnectTimeout=5;options.MultipleActiveResultSets=false;
            options.PersistSecurityInfo=false;options.Pooling=false;options.Enlist=false;
            await using var connection=new SqlConnection(options.ConnectionString);
            await connection.OpenAsync(ct);
            CommandDefinition Cmd(string sql,object? parameters=null)=>new(sql,parameters,commandTimeout:Timeout,cancellationToken:ct);

            // Effective permissions are a defense-in-depth check, not a substitute for provisioning a restricted login.
            var identity=await connection.QuerySingleAsync<SessionIdentity>(Cmd("""
                SELECT DB_NAME() AS Catalog, ORIGINAL_LOGIN() AS LoginName, SUSER_SNAME() AS EffectiveLogin,
                    USER_NAME() AS DatabaseUser, IS_SRVROLEMEMBER('sysadmin') AS SysAdmin;
                """));
            if(identity.Catalog!=catalogName||identity.LoginName!=options.UserID||identity.EffectiveLogin!=options.UserID||
                identity.DatabaseUser is null or "dbo" or "guest"||identity.SysAdmin!=0)throw Denied();

            var serverPermissions=await connection.QueryAsync<string>(Cmd("SELECT permission_name FROM sys.fn_my_permissions(NULL,'SERVER')"));
            if(serverPermissions.Any(p=>p is not ("CONNECT SQL" or "VIEW ANY DATABASE")))throw Denied();
            var databasePermissions=await connection.QueryAsync<string>(Cmd("SELECT permission_name FROM sys.fn_my_permissions(NULL,'DATABASE')"));
            if(databasePermissions.Any(p=>p is not ("CONNECT" or "VIEW ANY COLUMN ENCRYPTION KEY DEFINITION" or "VIEW ANY COLUMN MASTER KEY DEFINITION")))throw Denied();

            var objectName=SqlSourceMetadata.Quote(registered.Schema)+"."+SqlSourceMetadata.Quote(registered.EnName);
            var objectPermissions=(await connection.QueryAsync<string>(Cmd(
                "SELECT permission_name FROM sys.fn_my_permissions(@objectName,'OBJECT')",new{objectName}))).ToArray();
            if(!objectPermissions.Contains("SELECT")||objectPermissions.Any(p=>p is not ("SELECT" or "VIEW DEFINITION")))throw Denied();

            var rows=(await connection.QueryAsync<PhysicalColumn>(Cmd("""
                SELECT s.name AS [Schema], t.name AS ObjectName, c.name AS ColumnName,
                    CONVERT(int,c.system_type_id) AS SystemTypeId, c.is_nullable AS IsNullable,
                    CAST(CASE WHEN c.is_computed=1 OR c.is_hidden=1 OR c.is_masked=1 OR c.encryption_type IS NOT NULL
                        OR c.user_type_id<>c.system_type_id THEN 1 ELSE 0 END AS bit) AS Unsupported,
                    HAS_PERMS_BY_NAME(@objectName,'OBJECT','UPDATE',c.name,'COLUMN') AS CanUpdate
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.columns c ON c.object_id=t.object_id
                WHERE s.name=@schema AND t.name=@name AND t.is_external=0
                ORDER BY c.column_id;
                """,new{objectName,schema=registered.Schema,name=registered.EnName}))).ToArray();
            if(rows.Length==0||rows.Any(r=>r.Schema!=registered.Schema||r.ObjectName!=registered.EnName||r.CanUpdate!=0))throw Denied();
            SourceColumn Column(PhysicalColumn r)=>new(){Schema=r.Schema,ObjectName=r.ObjectName,ObjectType="Table",
                ColumnName=r.ColumnName,SystemTypeId=r.SystemTypeId,IsNullable=r.IsNullable};
            var all=new SqlSourceInfo("Table",registered.Schema,registered.EnName,rows.Select(Column).ToArray());
            var scope=SqlSourceMetadata.ResolveFilters(all,registered);
            if(scope.Organization==null||scope.Deleted==null||rows.Any(r=>r.Unsupported&&
                (r.ColumnName==scope.Organization.ColumnName||r.ColumnName==scope.Deleted.ColumnName)))throw Denied();
            var physical=all with{Columns=rows.Where(r=>!r.Unsupported).Select(Column).ToArray()};
            var plan=ScopedCustomQueryCompiler.Compile(draft,registered,physical,allowed,organization,values);

            // SQL Server describes the generated SELECT without executing its result rows.
            // Only generated text and declarations are passed as values to this fixed command.
            var description=(await connection.QueryAsync<Description>(Cmd("""
                SELECT column_ordinal AS Ordinal, name AS Name, system_type_id AS SqlType,
                    system_type_name AS SqlTypeName, max_length AS MaxLength, [precision] AS [Precision],
                    scale AS Scale, is_nullable AS Nullable, is_hidden AS Hidden, error_number AS ErrorNumber
                FROM sys.dm_exec_describe_first_result_set(@statement,@declarations,0)
                ORDER BY column_ordinal;
                """,new{statement=plan.Sql,declarations=plan.ParameterDeclarations}))).ToArray();
            if(description.Length!=plan.Outputs.Count)throw Denied();
            var result=new List<CustomQueryVerifiedColumn>();
            for(var i=0;i<description.Length;i++)
            {
                var column=description[i];var expected=plan.Outputs[i];
                if(column.ErrorNumber!=null||column.Hidden!=false||column.Ordinal!=expected.Ordinal||
                    column.Name!=expected.Name||column.SqlType!=expected.SqlType||string.IsNullOrWhiteSpace(column.SqlTypeName)||
                    column.MaxLength==null||column.Precision==null||column.Scale==null||column.Nullable==null)throw Denied();
                var label=draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==expected.Ordinal)?.Label??"ستون "+expected.Ordinal;
                result.Add(new(expected.Ordinal,label,expected.SqlType,column.SqlTypeName,column.MaxLength.Value,
                    column.Precision.Value,column.Scale.Value,column.Nullable.Value));
            }
            if(!preview)return new(result,Array.Empty<IReadOnlyList<string?>>(),false);
            if(result.Count>64||result.Any(c=>c.MaxLength<0||c.MaxLength>8000))throw Denied();
            // The input SQL is never sent. Bound the generated result, not the underlying aggregate.
            var sql="SELECT TOP (101) * FROM ("+plan.Sql+") AS [preview]";
            await using var reader=await connection.ExecuteReaderAsync(Cmd(sql,plan.Parameters));
            if(reader.FieldCount!=result.Count)throw Denied();
            for(var i=0;i<reader.FieldCount;i++)
                if(reader.GetName(i)!=plan.Outputs[i].Name)throw Denied();
            var data=new List<IReadOnlyList<string?>>();
            var totalChars=0;
            var hasMore=false;
            while(await reader.ReadAsync(ct))
            {
                if(data.Count==100){hasMore=true;break;}
                var row=new string?[result.Count];
                for(var i=0;i<row.Length;i++)
                {
                    if(await reader.IsDBNullAsync(i,ct))continue;
                    row[i]=Cell(reader.GetValue(i));
                    totalChars+=row[i]!.Length;
                    if(row[i]!.Length>8000||totalChars>250000)throw Denied();
                }
                data.Add(row);
            }
            if(await reader.NextResultAsync(ct))throw Denied();
            return new(result,data,hasMore);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private static string Cell(object value)=>value switch
    {
        string s=>s,
        DateTime dt=>dt.ToString("O",CultureInfo.InvariantCulture),
        Guid g=>g.ToString("D"),
        bool b=>b?"true":"false",
        byte or short or int or long or decimal or float or double=>((IFormattable)value).ToString(null,CultureInfo.InvariantCulture),
        _=>throw Denied()
    };

    private sealed class SessionIdentity
    {
        public string? Catalog {get;set;}
        public string? LoginName {get;set;}
        public string? EffectiveLogin {get;set;}
        public string? DatabaseUser {get;set;}
        public int? SysAdmin {get;set;}
    }
    private sealed class PhysicalColumn
    {
        public string Schema {get;set;}="";
        public string ObjectName {get;set;}="";
        public string ColumnName {get;set;}="";
        public int SystemTypeId {get;set;}
        public bool IsNullable {get;set;}
        public bool Unsupported {get;set;}
        public int? CanUpdate {get;set;}
    }
    private sealed class Description
    {
        public int? Ordinal {get;set;}
        public string? Name {get;set;}
        public int? SqlType {get;set;}
        public string? SqlTypeName {get;set;}
        public short? MaxLength {get;set;}
        public byte? Precision {get;set;}
        public byte? Scale {get;set;}
        public bool? Nullable {get;set;}
        public bool? Hidden {get;set;}
        public int? ErrorNumber {get;set;}
    }
}
