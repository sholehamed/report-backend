using System.Globalization;
using Application.Common.Exceptions;
using Application.Common.Interfaces;
using Application.Core.Permission_core;
using Application.Core.Report_core.Queries;
using Dapper;
using Domain.Entities;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;

namespace Infrastructure.Data;

// A separate, catalog-specific credential is mandatory; the legacy Dapper connection is never used.
public sealed class CustomQueryMetadataVerifier(IConfiguration configuration,CatalogQueryConnectionResolver? connections=null,
    IApplicationDbContext? db=null,ReportFieldPolicy? policy=null):ICustomQueryMetadataVerifier,ICustomQueryCompositionVerifier,IReportParameterTableLookupVerifier,IReportParameterQueryLookupVerifier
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

    public async Task<CustomQueryCompleteData> ReadComplete(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,
        IReadOnlyList<CustomQueryVerifiedColumn> expectedSchema,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||expectedSchema==null)throw Denied();
        var result=await Run(draft,catalogName,registered,allowed,organization,values,true,ct,expectedSchema,true);
        if(result.HasMore||!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
        return new(Array.AsReadOnly(result.Columns.ToArray()),
            Array.AsReadOnly(result.Rows.Select(row=>(IReadOnlyList<string?>)Array.AsReadOnly(row.ToArray())).ToArray()));
    }

    public async Task<long> StreamRows(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,
        IReadOnlyList<CustomQueryVerifiedColumn> expectedSchema,Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("Report:EnableIndependentStreaming")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        }
        RequireEnabled();
        var seconds=configuration.GetValue("ReportExport:Jobs:DatasetTimeoutSeconds",120);
        if(seconds is <10 or >600||sink==null||expectedSchema==null||expectedSchema.Count is <1 or >64||
            draft.CatalogGuid!=registered.SqlDatabaseGUID||string.IsNullOrWhiteSpace(catalogName))throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            await using var connection=await Open(draft.CatalogGuid,catalogName,token);
            var plan=await CompileReadPlan(connection,draft,registered,allowed,organization,values,token);
            var outputs=plan.Outputs.Select(o=>o with{Label=draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==o.Ordinal)?.Label??"ستون "+o.Ordinal}).ToArray();
            return await StreamPlan(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,outputs,
                expectedSchema,sink,seconds,RequireEnabled,token);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private static async Task<long> StreamPlan(SqlConnection connection,string statement,DynamicParameters parameters,
        string declarations,IReadOnlyList<ScopedQueryOutput> outputs,IReadOnlyList<CustomQueryVerifiedColumn> expectedSchema,
        Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,int seconds,Action RequireEnabled,CancellationToken token)
    {
        var described=await DescribeAndRead(connection,statement,parameters,declarations,outputs,false,token,expectedSchema);
        var columns=described.Columns;
        if(columns.Count is <1 or >64||columns.Any(col=>col.MaxLength<0||col.MaxLength>8000))throw Denied();
        // The authorized generated statement is the only data command.
        // No TOP sentinel, no Dapper buffered Query and no accumulated rows.
        var command=new CommandDefinition(statement,parameters,commandTimeout:seconds,cancellationToken:token);
        long count=0;
        await using(var reader=await connection.ExecuteReaderAsync(command))
        {
            if(reader.FieldCount!=columns.Count)throw Denied();
            for(var i=0;i<columns.Count;i++)
                if(reader.GetName(i)!=outputs[i].Name)throw Denied();
            while(await reader.ReadAsync(token))
            {
                token.ThrowIfCancellationRequested();
                RequireEnabled();
                var row=new string?[columns.Count];
                for(var i=0;i<row.Length;i++)
                {
                    if(await reader.IsDBNullAsync(i,token))continue;
                    row[i]=Cell(reader.GetValue(i));
                    if(row[i]!.Length>8000)throw Denied();
                }
                // Await each row before reading the next: consumer backpressure.
                await sink(Array.AsReadOnly(row),token);
                count=checked(count+1);
            }
            if(await reader.NextResultAsync(token))throw Denied();
        }
        RequireEnabled();token.ThrowIfCancellationRequested();
        return count;
    }

    private async Task<CustomQueryPreviewData> Run(CustomQueryDraft draft,string catalogName,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,bool preview,CancellationToken ct,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema=null,bool complete=false)
    {
        if(!configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||draft.CatalogGuid!=registered.SqlDatabaseGUID||
            string.IsNullOrWhiteSpace(catalogName))throw Denied();
        try
        {
            await using var connection=await Open(draft.CatalogGuid,catalogName,ct);
            var plan=await CompileReadPlan(connection,draft,registered,allowed,organization,values,ct);
            var outputs=plan.Outputs.Select(o=>o with{Label=draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==o.Ordinal)?.Label??"ستون "+o.Ordinal}).ToArray();
            return await DescribeAndRead(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,outputs,preview,ct,expectedSchema,complete);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    public async Task<IReadOnlyList<CustomQueryVerifiedColumn>> DescribeSource(string catalogName,ResolvedCompositionSource source,
        Guid organization,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        try
        {
            await using var connection=await Open(source.Registered.SqlDatabaseGUID,catalogName,ct);
            var physical=await ReadPhysical(connection,source.Registered,ct);
            ScopedDatasetInput input=source.Draft!=null
                ?new ScopedQueryDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.Draft,source.Values)
                :new ScopedTableDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.FieldGuids);
            var plan=ScopedDatasetComposition.CompileInput(input,organization,0);
            if(plan.Outputs.Count is <1 or >64)throw Denied();
            var outputs=plan.Outputs.Select(o=>o with{Label=source.Draft!=null
                ?source.Draft.OutputLabels?.SingleOrDefault(l=>l.Ordinal==o.Ordinal)?.Label??"ستون "+o.Ordinal
                :o.Label}).ToArray();
            return (await DescribeAndRead(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,outputs,false,ct)).Columns;
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    // Internal composed path: both inputs are resolved by the application and verified on this session.
    public Task<CustomQueryPreviewData> PreviewComposition(string catalogName,ResolvedCompositionSource left,
        ResolvedCompositionSource right,string joinKind,IReadOnlyList<DatasetJoinKey> keys,
        IReadOnlyList<DatasetColumnRef> projection,Guid organization,CancellationToken ct,bool preview=true,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema=null)
        =>RunComposition(catalogName,left,right,joinKind,keys,projection,organization,ct,preview,expectedSchema,false);

    public async Task<CustomQueryCompleteData> ReadCompleteComposition(string catalogName,ResolvedCompositionSource left,
        ResolvedCompositionSource right,string joinKind,IReadOnlyList<DatasetJoinKey> keys,
        IReadOnlyList<DatasetColumnRef> projection,Guid organization,
        IReadOnlyList<CustomQueryVerifiedColumn> expectedSchema,CancellationToken ct)
    {
        if(!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals")||expectedSchema==null)throw Denied();
        var result=await RunComposition(catalogName,left,right,joinKind,keys,projection,organization,ct,true,expectedSchema,true);
        if(result.HasMore||!configuration.GetValue<bool>("Report:EnableTableFooterDatasetTotals"))throw Denied();
        return new(Array.AsReadOnly(result.Columns.ToArray()),
            Array.AsReadOnly(result.Rows.Select(row=>(IReadOnlyList<string?>)Array.AsReadOnly(row.ToArray())).ToArray()));
    }

    public async Task<long> StreamComposition(string catalogName,ResolvedCompositionSource left,
        ResolvedCompositionSource right,string joinKind,IReadOnlyList<DatasetJoinKey> keys,
        IReadOnlyList<DatasetColumnRef> projection,Guid organization,
        IReadOnlyList<CustomQueryVerifiedColumn> expectedSchema,Func<IReadOnlyList<string?>,CancellationToken,ValueTask> sink,CancellationToken ct)
    {
        void RequireEnabled()
        {
            if(!configuration.GetValue<bool>("Report:EnableIndependentStreaming")||
                !configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
                !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
        }
        RequireEnabled();
        var seconds=configuration.GetValue("ReportExport:Jobs:DatasetTimeoutSeconds",120);
        if(seconds is <10 or >600||sink==null||expectedSchema==null||projection==null||
            expectedSchema.Count!=projection.Count||expectedSchema.Count is <1 or >64||
            left.Registered.SqlDatabaseGUID!=right.Registered.SqlDatabaseGUID)throw Denied();
        using var budget=CancellationTokenSource.CreateLinkedTokenSource(ct);
        budget.CancelAfter(TimeSpan.FromSeconds(seconds));
        var token=budget.Token;
        try
        {
            token.ThrowIfCancellationRequested();
            await using var connection=await Open(left.Registered.SqlDatabaseGUID,catalogName,token);
            var a=await ReadPhysical(connection,left.Registered,token);
            var b=await ReadPhysical(connection,right.Registered,token);
            ScopedDatasetInput Bind(ResolvedCompositionSource source,SqlSourceInfo physical)=>source.Draft!=null
                ?new ScopedQueryDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.Draft,source.Values)
                :new ScopedTableDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.FieldGuids);
            var plan=ScopedDatasetComposition.Compile(Bind(left,a),Bind(right,b),joinKind,keys,projection,organization);
            var outputs=plan.Outputs.Select(o=>new ScopedQueryOutput(o.Ordinal,"c"+o.Ordinal,o.Label,o.SqlType)).ToArray();
            return await StreamPlan(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,outputs,
                expectedSchema,sink,seconds,RequireEnabled,token);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private async Task<CustomQueryPreviewData> RunComposition(string catalogName,ResolvedCompositionSource left,
        ResolvedCompositionSource right,string joinKind,IReadOnlyList<DatasetJoinKey> keys,
        IReadOnlyList<DatasetColumnRef> projection,Guid organization,CancellationToken ct,bool preview,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema,bool complete)
    {
        if(!configuration.GetValue<bool>("Report:EnableComposedQueryPreview")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview")||
            left.Registered.SqlDatabaseGUID!=right.Registered.SqlDatabaseGUID)throw Denied();
        try
        {
            await using var connection=await Open(left.Registered.SqlDatabaseGUID,catalogName,ct);
            var a=await ReadPhysical(connection,left.Registered,ct);
            var b=await ReadPhysical(connection,right.Registered,ct);
            ScopedDatasetInput Bind(ResolvedCompositionSource source,SqlSourceInfo physical)=>source.Draft!=null
                ?new ScopedQueryDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.Draft,source.Values)
                :new ScopedTableDataset(source.InstanceGuid,source.Registered,physical,source.Allowed,source.FieldGuids);
            var plan=ScopedDatasetComposition.Compile(Bind(left,a),Bind(right,b),joinKind,keys,projection,organization);
            var outputs=plan.Outputs.Select(o=>new ScopedQueryOutput(o.Ordinal,"c"+o.Ordinal,o.Label,o.SqlType)).ToArray();
            return await DescribeAndRead(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,outputs,preview,ct,expectedSchema,complete);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private void RequireLookup()
    {
        if(!configuration.GetValue<bool>("Report:EnableParameterTableLookups")||
            !configuration.GetValue<bool>("Report:EnableReportParameterProfiles")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryMetadata")||
            !configuration.GetValue<bool>("Report:EnableCustomQueryPreview"))throw Denied();
    }

    private sealed record ProjectionProof(SqlSourceInfo View,ResolvedLookupBase Base,SqlSourceInfo BasePhysical);

    private static async Task<ProjectionProof?> ReadProjectionView(SqlConnection connection,Table registered,
        Func<string,string,CancellationToken,Task<ResolvedLookupBase?>> resolveBase,CancellationToken ct)
    {
        var view=await connection.QuerySingleOrDefaultAsync<LookupViewMetadata>(Command("""
            SELECT m.definition AS Definition, m.is_schema_bound AS SchemaBound
            FROM sys.views v JOIN sys.schemas s ON s.schema_id=v.schema_id
            LEFT JOIN sys.sql_modules m ON m.object_id=v.object_id
            WHERE s.name=@schema AND v.name=@name;
            """,new{schema=registered.Schema,name=registered.EnName},ct));
        if(view!=null)
        {
            var objectName=SqlSourceMetadata.Quote(registered.Schema)+"."+SqlSourceMetadata.Quote(registered.EnName);
            var permissions=(await connection.QueryAsync<string>(Command(
                "SELECT permission_name FROM sys.fn_my_permissions(@objectName,'OBJECT')",new{objectName},ct))).ToArray();
            if(!view.SchemaBound||!permissions.Contains("SELECT")||!permissions.Contains("VIEW DEFINITION"))throw Denied();
            var projection=LookupViewProjection.Parse(view.Definition,registered.Schema,registered.EnName);
            // Base projection execution must never bypass a column-level denial on the view.
            // Require the actual projected columns, in order, and SELECT on every one.
            var viewColumns=(await connection.QueryAsync<LookupViewColumnPermission>(Command("""
                SELECT c.name AS ColumnName,
                    HAS_PERMS_BY_NAME(@objectName,'OBJECT','SELECT',c.name,'COLUMN') AS CanSelect
                FROM sys.views v
                JOIN sys.schemas s ON s.schema_id=v.schema_id
                JOIN sys.columns c ON c.object_id=v.object_id
                WHERE s.name COLLATE Latin1_General_100_BIN2=@schema
                    AND v.name COLLATE Latin1_General_100_BIN2=@name
                ORDER BY c.column_id;
                """,new{objectName,schema=registered.Schema,name=registered.EnName},ct))).ToArray();
            if(!viewColumns.Select(c=>c.ColumnName).SequenceEqual(projection.Columns,StringComparer.Ordinal)||
                viewColumns.Any(c=>c.CanSelect!=1))throw Denied();
            var resolved=await resolveBase(projection.BaseSchema,projection.BaseName,ct)??throw Denied();
            if(resolved.Registered.SqlDatabaseGUID!=registered.SqlDatabaseGUID||resolved.Registered.GUID==registered.GUID||
                resolved.Registered.Schema!=projection.BaseSchema||resolved.Registered.EnName!=projection.BaseName)throw Denied();
            var physical=await ReadPhysical(connection,resolved.Registered,ct);
            var projected=projection.Columns.Select(n=>physical.Columns.SingleOrDefault(x=>x.ColumnName==n)??throw Denied()).ToArray();
            var viewPhysical=new SqlSourceInfo("View",registered.Schema,registered.EnName,projected);
            var viewScope=SqlSourceMetadata.ResolveFilters(viewPhysical,registered);
            var baseScope=SqlSourceMetadata.ResolveFilters(physical,resolved.Registered);
            if(!viewScope.HasRequiredFilters(registered)||!baseScope.HasRequiredFilters(resolved.Registered)||
                viewScope.Organization?.ColumnName!=baseScope.Organization?.ColumnName||
                viewScope.Deleted?.ColumnName!=baseScope.Deleted?.ColumnName)throw Denied();
            return new(viewPhysical,resolved,physical);
        }
        return null;
    }

    private async Task<ScopedQueryPlan> CompileReadPlan(SqlConnection connection,CustomQueryDraft draft,Table registered,
        IReadOnlyCollection<Field> allowed,Guid organization,IReadOnlyDictionary<string,string?> values,CancellationToken ct)
    {
        SqlSourceInfo physical;
        try{physical=await ReadPhysical(connection,registered,ct);}
        catch(ServiceExeption) when(db!=null&&policy!=null)
        {
            // Only a view proven on the same connection can take this fallback.
            // Re-resolve the current role's base grants on every verify, preview and stream.
            var role=policy!.Role;
            async Task<ResolvedLookupBase?> ResolveBase(string schema,string name,CancellationToken token)
            {
                var candidates=await db!.Table.AsNoTracking().Where(t=>t.SqlDatabaseGUID==registered.SqlDatabaseGUID&&
                    !t.IsDelete&&t.Schema==schema&&t.EnName==name).ToListAsync(token);
                var exact=candidates.Where(t=>t.Schema==schema&&t.EnName==name&&t.GUID!=registered.GUID).ToArray();
                if(exact.Length!=1)return null;
                var baseTable=exact[0];
                var baseFields=await policy!.AllowedFields(role).Where(f=>f.TableGUID==baseTable.GUID).ToListAsync(token);
                return new(baseTable,baseFields);
            }
            var proof=await ReadProjectionView(connection,registered,ResolveBase,ct);
            if(proof==null)throw;
            return ScopedCustomQueryCompiler.CompileProjectionView(draft,registered,proof.View,allowed,
                proof.Base.Registered,proof.BasePhysical,proof.Base.Allowed,organization,values);
        }
        return ScopedCustomQueryCompiler.Compile(draft,registered,physical,allowed,organization,values);
    }

    private static async Task<ScopedTableDataset> LookupDataset(SqlConnection connection,ResolvedParameterTableSource source,Guid[] fields,CancellationToken ct)
    {
        var registered=source.Registered;
        if(source.ResolveViewBase!=null)
        {
            var proof=await ReadProjectionView(connection,registered,source.ResolveViewBase,ct);
            if(proof!=null)
            {
                var mapped=fields.Select(id=>{
                    var viewField=source.Allowed.SingleOrDefault(f=>f.GUID==id&&!f.IsDelete&&f.TableGUID==registered.GUID)??throw Denied();
                    if(!proof.View.Columns.Any(c=>c.ColumnName==viewField.EnName))throw Denied();
                    var baseField=proof.Base.Allowed.SingleOrDefault(f=>!f.IsDelete&&f.TableGUID==proof.Base.Registered.GUID&&f.EnName==viewField.EnName)??throw Denied();
                    return baseField.GUID;
                }).ToArray();
                return new(Guid.NewGuid(),proof.Base.Registered,proof.BasePhysical,proof.Base.Allowed,mapped);
            }
        }
        var table=await ReadPhysical(connection,registered,ct);
        return new(Guid.NewGuid(),registered,table,source.Allowed,fields);
    }

    private sealed class LookupViewColumnPermission
    {
        public string ColumnName {get;set;}="";
        public int? CanSelect {get;set;}
    }

    private sealed class LookupViewMetadata
    {
        public string? Definition {get;set;}
        public bool SchemaBound {get;set;}
    }

    private static async Task<ScopedQueryPlan> LookupPlan(SqlConnection connection,ResolvedParameterTableSource source,CancellationToken ct)
    {
        var baseFields=source.DisplayField==null?new[]{source.Field.GUID}:new[]{source.Field.GUID,source.DisplayField.GUID};
        var conditions=source.Conditions??Array.Empty<ResolvedParameterLookupCondition>();
        if(conditions.Count>8)throw Denied();
        var fields=baseFields.Concat(conditions.Select(x=>x.Field.GUID)).ToArray();
        var dataset=await LookupDataset(connection,source,fields,ct);
        var plan=ScopedDatasetComposition.CompileInput(dataset,source.Organization,0);
        if(plan.Outputs.Count!=fields.Length||plan.Outputs[0].Name!="field1"||
            !ReportParameterLookupTypes.Compatible(source.Type,plan.Outputs[0].SqlType))throw Denied();
        var described=await DescribeAndRead(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,plan.Outputs,false,ct);
        var valueColumn=described.Columns[0];
        if(!ReportParameterLookupTypes.CompatibleMetadata(source.Type,valueColumn.SqlType,valueColumn.Precision,valueColumn.Scale,valueColumn.MaxLength))throw Denied();
        if(source.DisplayField!=null&&(plan.Outputs[1].Name!="field2"||
            !ReportParameterLookupTypes.DisplayCompatible(described.Columns[1].SqlType,described.Columns[1].MaxLength)))throw Denied();
        for(var i=0;i<conditions.Count;i++)
        {
            var condition=conditions[i];var column=plan.Outputs[baseFields.Length+i];
            var metadata=described.Columns[baseFields.Length+i];
            if(column.Name!="field"+(baseFields.Length+i+1)||
                !ReportParameterLookupTypes.CompatibleMetadata(condition.Type,metadata.SqlType,metadata.Precision,metadata.Scale,metadata.MaxLength))throw Denied();
            if(condition.Value!=null)
            {
                var (value,type)=ReportParameterScalar.Parse(condition.Type,true,condition.Value);
                plan.Parameters.Add("cascade"+i,value,type,size:type==System.Data.DbType.String?4000:null,precision:type==System.Data.DbType.Decimal?(byte)28:null,scale:type==System.Data.DbType.Decimal?(byte)8:type==System.Data.DbType.DateTime2?(byte)7:null);
            }
        }
        return plan;
    }

    // Only fixed expressions over compiler-generated aliases. Never interpolate caller labels, search or identifiers.
    private const string DisplayExpression="LTRIM(RTRIM(CONVERT(nvarchar(256),[field2]))) COLLATE Latin1_General_100_BIN2";
    private static string TextKey(string expression)=>"CONVERT(nvarchar(4000),"+expression+") COLLATE Latin1_General_100_BIN2";
    // SQL equality pads trailing spaces even under BIN2, so byte length must agree too.
    private static string ExactText(string field,string parameter)
        =>"("+TextKey(field)+" = "+TextKey(parameter)+" AND DATALENGTH("+TextKey(field)+") = DATALENGTH("+TextKey(parameter)+"))";
    private static string TextEligible(string type)=>type=="text"?" AND LEN(LTRIM(RTRIM([field1]))) > 0":"";
    private static string Eligible(ResolvedParameterTableSource source)
    {
        var predicate="[field1] IS NOT NULL"+TextEligible(source.Type)+(source.DisplayField==null?"":" AND [field2] IS NOT NULL AND LEN("+DisplayExpression+") > 0");
        var conditions=source.Conditions??Array.Empty<ResolvedParameterLookupCondition>();
        var firstOrdinal=source.DisplayField==null?2:3;
        for(var i=0;i<conditions.Count;i++)
        {
            var field="[field"+(firstOrdinal+i)+"]";var parameter="@cascade"+i;
            predicate+=conditions[i].Value==null?" AND 1=0":" AND "+(conditions[i].Type=="text"?ExactText(field,parameter):field+" = "+parameter);
        }
        return predicate;
    }
    private static string LabelExpression(string type,bool display)
        =>display?"MIN("+DisplayExpression+")":
            type=="date"?"CONVERT(nvarchar(10),[field1],23)":
            type=="datetime"?"CONVERT(nvarchar(19),[field1],126)+N\'.\'+RIGHT(N\'0000000\'+CONVERT(nvarchar(7),DATEPART(nanosecond,[field1])/100),7)":
            type=="identifier"?"LOWER(CONVERT(nvarchar(36),[field1]))":
            type=="boolean"?"CASE WHEN [field1] = 1 THEN N'true' ELSE N'false' END":
            type=="text"?TextKey("[field1]"):"CONVERT(nvarchar(32),[field1])";

    public async Task<IReadOnlyList<LookupForeignKeyReference>> ForeignKeys(ResolvedParameterTableSource source,CancellationToken ct)
    {
        RequireLookup();
        if(!configuration.GetValue<bool>("Report:EnableParameterFkSuggestions")||source.Type is not ("integer" or "identifier"))throw Denied();
        try
        {
            await using var connection=await Open(source.Registered.SqlDatabaseGUID,source.CatalogName,ct);
            // Do not infer foreign keys from a view or from a manually registered relation.
            _=await ReadPhysical(connection,source.Registered,ct);
            _=await LookupPlan(connection,source,ct);
            var references=await connection.QueryAsync<LookupForeignKeyReference>(Command("""
                SELECT DISTINCT TOP (20) ds.name AS [Schema], dt.name AS [Table], dc.name AS [Column]
                FROM sys.foreign_keys fk
                JOIN sys.foreign_key_columns fkc ON fkc.constraint_object_id=fk.object_id
                JOIN sys.tables st ON st.object_id=fkc.parent_object_id
                JOIN sys.schemas ss ON ss.schema_id=st.schema_id
                JOIN sys.columns sc ON sc.object_id=st.object_id AND sc.column_id=fkc.parent_column_id
                JOIN sys.tables dt ON dt.object_id=fkc.referenced_object_id
                JOIN sys.schemas ds ON ds.schema_id=dt.schema_id
                JOIN sys.columns dc ON dc.object_id=dt.object_id AND dc.column_id=fkc.referenced_column_id
                WHERE ss.name COLLATE Latin1_General_100_BIN2=@schema
                  AND st.name COLLATE Latin1_General_100_BIN2=@name
                  AND sc.name COLLATE Latin1_General_100_BIN2=@column
                  AND fk.is_disabled=0 AND fk.is_not_trusted=0
                  AND fk.is_not_for_replication=0
                  AND (SELECT COUNT(*) FROM sys.foreign_key_columns f WHERE f.constraint_object_id=fk.object_id)=1
                ORDER BY [Schema],[Table],[Column];
                """,new{schema=source.Registered.Schema,name=source.Registered.EnName,column=source.Field.EnName},ct));
            return references.ToArray();
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    public async Task<ReportParameterLookupPage> Options(ResolvedParameterTableSource source,int page,CancellationToken ct,string? search=null)
    {
        RequireLookup();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        if(page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        try
        {
            await using var connection=await Open(source.Registered.SqlDatabaseGUID,source.CatalogName,ct);
            var plan=await LookupPlan(connection,source,ct);
            return await ReadLookupOptions(connection,plan,source.Type,source.DisplayField!=null,Eligible(source),page,search,ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private static async Task<ReportParameterLookupPage> ReadLookupOptions(SqlConnection connection,ScopedQueryPlan plan,
        string type,bool display,string eligible,int page,string? search,CancellationToken ct)
    {
        plan.Parameters.Add("lookupOffset",(page-1)*ReportParameterLookupTypes.PageSize,System.Data.DbType.Int32);
        var key=type=="text"?TextKey("[field1]"):"[field1]";
        var grouped="SELECT "+key+" AS [field1], "+LabelExpression(type,display)+" AS [label] FROM ("+plan.Sql+
            ") AS [lookup] WHERE "+eligible+" GROUP BY "+key+(type=="text"?", DATALENGTH("+key+")":"");
        var sql="SELECT [field1],[label] FROM ("+grouped+") AS [options]";
        if(search!=null)
        {
            plan.Parameters.Add("lookupSearch",search,System.Data.DbType.String,size:128);
            sql+=" WHERE CHARINDEX(@lookupSearch COLLATE Latin1_General_100_BIN2,[label] COLLATE Latin1_General_100_BIN2)>0";
        }
        sql+=" ORDER BY [field1]"+(type=="text"?", DATALENGTH([field1])":"")+" OFFSET @lookupOffset ROWS FETCH NEXT 51 ROWS ONLY";
        await using var reader=await connection.ExecuteReaderAsync(Command(sql,plan.Parameters,ct));
        if(reader.FieldCount!=2||reader.GetName(0)!="field1"||reader.GetName(1)!="label")throw Denied();
        var options=new List<ReportParameterOption>();var more=false;
        while(await reader.ReadAsync(ct))
        {
            if(options.Count==ReportParameterLookupTypes.PageSize){more=true;break;}
            if(await reader.IsDBNullAsync(0,ct)||await reader.IsDBNullAsync(1,ct))throw Denied();
            var raw=reader.GetValue(0);
            var value=type=="date"&&raw is DateTime day?day.ToString("yyyy-MM-dd",CultureInfo.InvariantCulture):
                type=="datetime"&&raw is DateTime instant?instant.ToString("yyyy-MM-dd\'T\'HH:mm:ss.fffffff",CultureInfo.InvariantCulture):Cell(raw);
            _=ReportParameterScalar.Parse(type,true,value);
            var label=reader.GetString(1);
            if(label.Length is <1 or >256)throw Denied();
            options.Add(new(value,!display?value:label));
        }
        if(await reader.NextResultAsync(ct))throw Denied();
        return new(page,more,options);
    }

    private static Task<bool> LookupContains(SqlConnection connection,ScopedQueryPlan plan,string scalarType,string eligible,string value,CancellationToken ct)
    {
        var (parsed,type)=ReportParameterScalar.Parse(scalarType,true,value);
        var parameters=new DynamicParameters(plan.Parameters);
        parameters.Add("lookupValue",parsed,type,size:type==System.Data.DbType.String?4000:null,precision:type==System.Data.DbType.Decimal?(byte)28:null,scale:type==System.Data.DbType.Decimal?(byte)8:type==System.Data.DbType.DateTime2?(byte)7:null);
        var sql="SELECT CAST(CASE WHEN EXISTS (SELECT 1 FROM ("+plan.Sql+
            ") AS [lookup] WHERE "+eligible+" AND "+(scalarType=="text"?ExactText("[field1]","@lookupValue"):"[field1] = @lookupValue")+") THEN 1 ELSE 0 END AS bit)";
        return connection.QuerySingleAsync<bool>(Command(sql,parameters,ct));
    }

    public async Task<bool> Contains(ResolvedParameterTableSource source,string value,CancellationToken ct)
    {
        RequireLookup();
        try
        {
            await using var connection=await Open(source.Registered.SqlDatabaseGUID,source.CatalogName,ct);
            var plan=await LookupPlan(connection,source,ct);
            return await LookupContains(connection,plan,source.Type,Eligible(source),value,ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    public async Task VerifyValues(ResolvedParameterTableSource source,IReadOnlyList<string> values,CancellationToken ct)
    {
        RequireLookup();
        if(values==null||values.Count>2)throw Denied();
        try
        {
            await using var connection=await Open(source.Registered.SqlDatabaseGUID,source.CatalogName,ct);
            var plan=await LookupPlan(connection,source,ct);
            foreach(var value in values)
                if(!await LookupContains(connection,plan,source.Type,Eligible(source),value,ct))throw Denied();
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private static async Task<ScopedQueryPlan> QueryLookupPlan(SqlConnection connection,ResolvedParameterQuerySource source,CancellationToken ct)
    {
        var descriptor=source.Source;
        if(!ReportParameterQueryLookupShape.Valid(descriptor))throw Denied();
        IReadOnlyDictionary<string,string?> values;
        if(source.BoundValues==null)
        {
            if(source.Draft.Parameters.Any(p=>p.Source!="system"))throw Denied();
            values=new Dictionary<string,string?>();
        }
        else
        {
            // Validate again at the infrastructure boundary. Declared SQL types are authoritative.
            var declarations=source.Draft.Parameters.Where(p=>p.Source=="user").ToDictionary(p=>p.Name,StringComparer.OrdinalIgnoreCase);
            values=ReportParameterQueryInputBinding.Bind(source.Draft,source.BoundValues.Select(pair=>
                new QueryLookupInput(pair.Key,declarations.TryGetValue(pair.Key,out var parameter)?parameter.Type:"",pair.Value)).ToArray());
        }
        var physical=await ReadPhysical(connection,source.Registered,ct);
        var plan=ScopedCustomQueryCompiler.Compile(source.Draft,source.Registered,physical,source.Allowed,source.Organization,values);
        var described=await DescribeAndRead(connection,plan.Sql,plan.Parameters,plan.ParameterDeclarations,plan.Outputs,false,ct);
        var ordinal=descriptor.ValueOrdinal;
        if(ordinal>plan.Outputs.Count||!ReportParameterLookupTypes.CompatibleMetadata(descriptor.Type,described.Columns[ordinal-1].SqlType,described.Columns[ordinal-1].Precision,described.Columns[ordinal-1].Scale,described.Columns[ordinal-1].MaxLength))
            throw Denied();
        var output=plan.Outputs[ordinal-1];
        var projection="[queryOptions]."+SqlSourceMetadata.Quote(output.Name)+" AS [field1]";
        var outputs=new List<ScopedQueryOutput>{output with{Ordinal=1,Name="field1"}};
        if(descriptor.DisplayOrdinal is int displayOrdinal)
        {
            if(displayOrdinal>plan.Outputs.Count)throw Denied();
            var display=described.Columns[displayOrdinal-1];
            if(!ReportParameterLookupTypes.DisplayCompatible(display.SqlType,display.MaxLength))throw Denied();
            var displayOutput=plan.Outputs[displayOrdinal-1];
            projection+=", [queryOptions]."+SqlSourceMetadata.Quote(displayOutput.Name)+" AS [field2]";
            outputs.Add(displayOutput with{Ordinal=2,Name="field2"});
        }
        var statement="SELECT "+projection+" FROM ("+plan.Sql+") AS [queryOptions]";
        _=await DescribeAndRead(connection,statement,plan.Parameters,plan.ParameterDeclarations,outputs,false,ct);
        return new(statement,plan.Parameters,outputs,plan.ParameterDeclarations);
    }

    private static string QueryEligible(string type,bool display)
        =>"[field1] IS NOT NULL"+TextEligible(type)+(display?" AND [field2] IS NOT NULL AND LEN("+DisplayExpression+") > 0":"");

    public async Task<ReportParameterLookupPage> QueryOptions(ResolvedParameterQuerySource source,int page,string? search,CancellationToken ct)
    {
        if(!ReportParameterQueryLookupShape.Enabled(configuration)||source.BoundValues!=null&&!ReportParameterQueryInputBinding.Enabled(configuration)||page<1||page>ReportParameterLookupTypes.MaxPage)throw Denied();
        search=ReportParameterLookupTypes.NormalizeSearch(search);
        try
        {
            await using var connection=await Open(source.Draft.CatalogGuid,source.CatalogName,ct);
            var plan=await QueryLookupPlan(connection,source,ct);
            var display=source.Source.DisplayOrdinal.HasValue;
            return await ReadLookupOptions(connection,plan,source.Source.Type,display,QueryEligible(source.Source.Type,display),page,search,ct);
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    public async Task VerifyQueryValues(ResolvedParameterQuerySource source,IReadOnlyList<string> values,CancellationToken ct)
    {
        if(!ReportParameterQueryLookupShape.Enabled(configuration)||source.BoundValues!=null&&!ReportParameterQueryInputBinding.Enabled(configuration)||values==null||values.Count>2)throw Denied();
        try
        {
            await using var connection=await Open(source.Draft.CatalogGuid,source.CatalogName,ct);
            var plan=await QueryLookupPlan(connection,source,ct);
            foreach(var value in values)
                if(!await LookupContains(connection,plan,source.Source.Type,QueryEligible(source.Source.Type,source.Source.DisplayOrdinal.HasValue),value,ct))
                    throw Denied();
        }
        catch(OperationCanceledException) when(ct.IsCancellationRequested){throw;}
        catch(Exception){throw Denied();}
    }

    private async Task<SqlConnection> Open(Guid catalogGuid,string catalogName,CancellationToken ct)
    {
        var secret=connections!=null?await connections.Resolve(catalogGuid,catalogName,ct):
            !CatalogQueryConnectionResolver.Enabled(configuration)?CatalogQueryConnectionResolver.Legacy(configuration,catalogGuid):throw Denied();
        return await OpenCatalogConnection(secret,catalogName,ct);
    }

    // SQL role is operator-selected (including sa). Only server-generated SELECTs
    // are executed; field grants and organization/soft-delete scopes remain mandatory.
    internal static async Task<SqlConnection> OpenCatalogConnection(string? secret,string catalogName,CancellationToken ct)
    {
            if(string.IsNullOrWhiteSpace(secret))throw Denied();
            var options=new SqlConnectionStringBuilder(secret);
            if(options.IntegratedSecurity||string.IsNullOrWhiteSpace(options.UserID)||string.IsNullOrEmpty(options.Password)||
                options.InitialCatalog!=catalogName||string.IsNullOrWhiteSpace(options.DataSource)||
                !string.IsNullOrEmpty(options.AttachDBFilename))throw Denied();
            options.ApplicationIntent=ApplicationIntent.ReadOnly;
            options.ConnectTimeout=5;options.MultipleActiveResultSets=false;
            options.PersistSecurityInfo=false;options.Pooling=false;options.Enlist=false;
            var connection=new SqlConnection(options.ConnectionString);
            try
            {
            await connection.OpenAsync(ct);
            CommandDefinition Cmd(string sql,object? parameters=null)=>new(sql,parameters,commandTimeout:Timeout,cancellationToken:ct);

            var identity=await connection.QuerySingleAsync<SessionIdentity>(Cmd("""
                SELECT DB_NAME() AS Catalog, ORIGINAL_LOGIN() AS LoginName, SUSER_SNAME() AS EffectiveLogin;
                """));
            if(identity.Catalog!=catalogName||!string.Equals(identity.LoginName,options.UserID,StringComparison.OrdinalIgnoreCase)||
                !string.Equals(identity.EffectiveLogin,identity.LoginName,StringComparison.Ordinal))throw Denied();

            return connection;
            }
            catch{await connection.DisposeAsync();throw;}
    }

    private static CommandDefinition Command(string sql,object? parameters,CancellationToken ct)
        =>new(sql,parameters,commandTimeout:Timeout,cancellationToken:ct);

    private static async Task<SqlSourceInfo> ReadPhysical(SqlConnection connection,Table registered,CancellationToken ct)
    {
        CommandDefinition Cmd(string sql,object? parameters=null)=>Command(sql,parameters,ct);
            var objectName=SqlSourceMetadata.Quote(registered.Schema)+"."+SqlSourceMetadata.Quote(registered.EnName);
            var objectPermissions=(await connection.QueryAsync<string>(Cmd(
                "SELECT permission_name FROM sys.fn_my_permissions(@objectName,'OBJECT')",new{objectName}))).ToArray();
            if(!objectPermissions.Contains("SELECT"))throw Denied();

            var rows=(await connection.QueryAsync<PhysicalColumn>(Cmd("""
                SELECT s.name AS [Schema], t.name AS ObjectName, c.name AS ColumnName,
                    CONVERT(int,c.system_type_id) AS SystemTypeId, c.is_nullable AS IsNullable,
                    CAST(CASE WHEN c.is_computed=1 OR c.is_hidden=1 OR c.is_masked=1 OR c.encryption_type IS NOT NULL
                        OR c.user_type_id<>c.system_type_id THEN 1 ELSE 0 END AS bit) AS Unsupported
                FROM sys.tables t
                JOIN sys.schemas s ON s.schema_id=t.schema_id
                JOIN sys.columns c ON c.object_id=t.object_id
                WHERE s.name=@schema AND t.name=@name AND t.is_external=0
                ORDER BY c.column_id;
                """,new{objectName,schema=registered.Schema,name=registered.EnName}))).ToArray();
            if(rows.Length==0||rows.Any(r=>r.Schema!=registered.Schema||r.ObjectName!=registered.EnName))throw Denied();
            SourceColumn Column(PhysicalColumn r)=>new(){Schema=r.Schema,ObjectName=r.ObjectName,ObjectType="Table",
                ColumnName=r.ColumnName,SystemTypeId=r.SystemTypeId,IsNullable=r.IsNullable};
            var all=new SqlSourceInfo("Table",registered.Schema,registered.EnName,rows.Select(Column).ToArray());
            var scope=SqlSourceMetadata.ResolveFilters(all,registered);
            if(!scope.HasRequiredFilters(registered)||rows.Any(r=>r.Unsupported&&
                (r.ColumnName==scope.Organization?.ColumnName||r.ColumnName==scope.Deleted?.ColumnName)))throw Denied();
            return all with{Columns=rows.Where(r=>!r.Unsupported).Select(Column).ToArray()};
    }

    private static async Task<CustomQueryPreviewData> DescribeAndRead(SqlConnection connection,string statement,
        DynamicParameters parameters,string declarations,IReadOnlyList<ScopedQueryOutput> outputs,bool preview,CancellationToken ct,
        IReadOnlyList<CustomQueryVerifiedColumn>? expectedSchema=null,bool complete=false)
    {
        CommandDefinition Cmd(string sql,object? args=null)=>Command(sql,args,ct);
            // SQL Server describes the generated SELECT without executing its result rows.
            // Only generated text and declarations are passed as values to this fixed command.
            var description=(await connection.QueryAsync<Description>(Cmd("""
                SELECT column_ordinal AS Ordinal, name AS Name, system_type_id AS SqlType,
                    system_type_name AS SqlTypeName, max_length AS MaxLength, [precision] AS [Precision],
                    scale AS Scale, is_nullable AS Nullable, is_hidden AS Hidden, error_number AS ErrorNumber
                FROM sys.dm_exec_describe_first_result_set(@statement,@declarations,0)
                ORDER BY column_ordinal;
                """,new{statement,declarations=string.IsNullOrEmpty(declarations)?null:declarations}))).ToArray();
            if(description.Length!=outputs.Count)throw Denied();
            var result=new List<CustomQueryVerifiedColumn>();
            for(var i=0;i<description.Length;i++)
            {
                var column=description[i];var expected=outputs[i];
                if(column.ErrorNumber!=null||column.Hidden!=false||column.Ordinal!=expected.Ordinal||
                    column.Name!=expected.Name||column.SqlType!=expected.SqlType||string.IsNullOrWhiteSpace(column.SqlTypeName)||
                    column.MaxLength==null||column.Precision==null||column.Scale==null||column.Nullable==null)throw Denied();
                var label=expected.Label;
                result.Add(new(expected.Ordinal,label,expected.SqlType,column.SqlTypeName,column.MaxLength.Value,
                    column.Precision.Value,column.Scale.Value,column.Nullable.Value));
            }
            if(expectedSchema!=null&&!expectedSchema.SequenceEqual(result))throw Denied();
            if(!preview)return new(result,Array.Empty<IReadOnlyList<string?>>(),false);
            if(result.Count>64||result.Any(c=>c.MaxLength<0||c.MaxLength>8000))throw Denied();
            // The input SQL is never sent. Bound the generated result, not the underlying aggregate.
            var limit=complete?ReportTableFooterContract.MaxRows:100;
            var maxChars=complete?4_000_000:250_000;
            // Both bounds are server constants. The sentinel row detects overflow, not a page.
            var sql="SELECT TOP ("+(limit+1).ToString(CultureInfo.InvariantCulture)+") * FROM ("+statement+") AS [preview]";
            await using var reader=await connection.ExecuteReaderAsync(Cmd(sql,parameters));
            if(reader.FieldCount!=result.Count)throw Denied();
            for(var i=0;i<reader.FieldCount;i++)
                if(reader.GetName(i)!=outputs[i].Name)throw Denied();
            var data=new List<IReadOnlyList<string?>>();
            var totalChars=0;
            var hasMore=false;
            while(await reader.ReadAsync(ct))
            {
                if(data.Count==limit){if(complete)throw Denied();hasMore=true;break;}
                var row=new string?[result.Count];
                for(var i=0;i<row.Length;i++)
                {
                    if(await reader.IsDBNullAsync(i,ct))continue;
                    row[i]=Cell(reader.GetValue(i));
                    totalChars+=row[i]!.Length;
                    if(row[i]!.Length>8000||totalChars>maxChars)throw Denied();
                }
                data.Add(row);
            }
            if(await reader.NextResultAsync(ct))throw Denied();
            return new(result,data,hasMore);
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
    }
    private sealed class PhysicalColumn
    {
        public string Schema {get;set;}="";
        public string ObjectName {get;set;}="";
        public string ColumnName {get;set;}="";
        public int SystemTypeId {get;set;}
        public bool IsNullable {get;set;}
        public bool Unsupported {get;set;}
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
