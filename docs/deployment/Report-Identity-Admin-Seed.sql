/*
   RPT-43 real deployment | SQL Server | HEMO-ASD-compatible Identity model
   Source: report-backend RPT-42 (176 actually registered Report endpoints).
   Run in the IDENTITY database, not report metadata or source databases.
   Review the live Swagger manifest first (see adjacent guide).
   Default @Apply=0 is READ ONLY. @Apply=1 needs an exclusive maintenance window.
   Optionally provisions a signed UserRole for an existing user, with legitimate
   Identity signing material provided locally by the authorized operator.
   Does not create users, elevate to root, alter existing rows, switch off security,
   assign field access or activate unregistered jobs endpoints.
*/
SET NOCOUNT ON;
SET XACT_ABORT ON;

DECLARE @Apply bit = 0;
DECLARE @ExpectedDatabase sysname = N''; -- exact Identity database name
DECLARE @AuditUserGUID uniqueidentifier = NULL; -- existing administrator who performs this change
DECLARE @UserGUID uniqueidentifier = NULL; -- existing user to receive Report Admin; NULL = role-only seed
DECLARE @MembershipOrgGUID uniqueidentifier = NULL; -- normally NULL: use RoleOrgGUID; mandatory for global role assignment
DECLARE @MembershipExpiresAt datetime2(0) = NULL; -- NULL = one year from Identity/SQL local time
-- HEMO UserRole.GetSign uses SHA256(UTF8(lowercase GUIDs + local-culture DateTime.ToString()
-- + Gkey + Identity signing suffix)). Do NOT commit/print the real suffix. Provide it only
-- in the authorized private SQL session; existing valid membership does not need re-signing.
DECLARE @UserRoleSignSuffix nvarchar(512) = TRY_CONVERT(nvarchar(512),SESSION_CONTEXT(N'ReportUserRoleSignSuffix'));
DECLARE @IdentitySigningCulture nvarchar(32) = N'en-US'; -- match deployed Identity culture; verified against an existing signed row
DECLARE @ReportSubsystemGUID uniqueidentifier = NULL; -- existing Report subsystem; never Identity GUID
DECLARE @CreateSubsystem bit = 0; -- set only to provision a new dedicated Report subsystem
DECLARE @ReportHost nvarchar(256) = N''; -- host reachable FROM GATEWAY, no scheme or path
DECLARE @ReportPort int = 1006;
DECLARE @RoleOrgGUID uniqueidentifier = NULL; -- existing organization GUID
DECLARE @AllowGlobalRole bit = 0; -- explicit opt-in if role is not scoped to one organization
DECLARE @RoleName nvarchar(256) = N'ادمین گزارش‌ساز';
DECLARE @GrantIdentityRoleRead bit = 1; -- GET /Identity/Role/FindAll, needed by field permissions UI
DECLARE @ConfirmLiveSwagger bit = 0; -- change to 1 only after validating exact live routes

DECLARE @ApiSpec table (
  [Family] nvarchar(60) NOT NULL, [Method] varchar(8) NOT NULL, [ApiPath] nvarchar(256) NOT NULL,
  [Title] nvarchar(256) NOT NULL, [Score] int NOT NULL,
  PRIMARY KEY ([Method],[ApiPath])
);
INSERT @ApiSpec VALUES
 (N'ConditionGroup','get',N'/Report/ConditionGroup/FindAll',N'Report ConditionGroupFindAll',0),
 (N'ConditionGroup','get',N'/Report/ConditionGroup/ConditionGroupFindByReport',N'Report ConditionGroupFindByReport',0),
 (N'ConditionGroup','post',N'/Report/ConditionGroup/BindPaging',N'Report GetConditionGroupWithPagination',0),
 (N'ConditionGroup','post',N'/Report/ConditionGroup',N'Report CreateConditionGroup',0),
 (N'ConditionGroup','put',N'/Report/ConditionGroup',N'Report UpdateConditionGroup',0),
 (N'ConditionGroup','get',N'/Report/ConditionGroup/{Guid}',N'Report GetConditionGroupById',1),
 (N'ConditionGroup','delete',N'/Report/ConditionGroup/{Guid}',N'Report DeleteConditionGroup',1),
 (N'CustomPrintFonts','get',N'/Report/CustomPrintFonts/List',N'Report CustomPrintFontList',0),
 (N'CustomPrintFonts','post',N'/Report/CustomPrintFonts/Create',N'Report CustomPrintFontCreate',0),
 (N'CustomPrintFonts','post',N'/Report/CustomPrintFonts/{familyId}/{versionId}/Versions',N'Report CustomPrintFontAddVersion',5),
 (N'Field','get',N'/Report/Field/FindAll',N'Report FieldFindAll',0),
 (N'Field','get',N'/Report/Field/Cmb',N'Report FieldCmb',0),
 (N'Field','post',N'/Report/Field/BindPaging',N'Report GetFieldWithPagination',0),
 (N'Field','post',N'/Report/Field',N'Report CreateField',0),
 (N'Field','put',N'/Report/Field',N'Report UpdateField',0),
 (N'Field','get',N'/Report/Field/{Guid}',N'Report GetFieldById',1),
 (N'Field','delete',N'/Report/Field/{Guid}',N'Report DeleteField',1),
 (N'Operator','get',N'/Report/Operator/FindAll',N'Report OperatorFindAll',0),
 (N'Operator','post',N'/Report/Operator/BindPaging',N'Report GetOperatorWithPagination',0),
 (N'Operator','post',N'/Report/Operator',N'Report CreateOperator',0),
 (N'Operator','put',N'/Report/Operator',N'Report UpdateOperator',0),
 (N'Operator','get',N'/Report/Operator/{Guid}',N'Report GetOperatorById',1),
 (N'Operator','delete',N'/Report/Operator/{Guid}',N'Report DeleteOperator',1),
 (N'Permission','get',N'/Report/Permission/Scope/{roleGuid}/{sqlDatabaseGuid}',N'Report GetScope',3),
 (N'Permission','put',N'/Report/Permission/Scope',N'Report ChangeScope',0),
 (N'ReportCategory','get',N'/Report/ReportCategory/FindAll',N'Report ReportCategoryFindAll',0),
 (N'ReportCategory','post',N'/Report/ReportCategory/BindPaging',N'Report GetReportCategoryWithPagination',0),
 (N'ReportCategory','post',N'/Report/ReportCategory',N'Report CreateReportCategory',0),
 (N'ReportCategory','put',N'/Report/ReportCategory',N'Report UpdateReportCategory',0),
 (N'ReportCategory','get',N'/Report/ReportCategory/{Guid}',N'Report GetReportCategoryById',1),
 (N'ReportCategory','delete',N'/Report/ReportCategory/{Guid}',N'Report DeleteReportCategory',1),
 (N'Report','get',N'/Report/Report/FindAll',N'Report ReportFindAll',0),
 (N'Report','post',N'/Report/Report/BindPaging',N'Report GetReportWithPagination',0),
 (N'Report','post',N'/Report/Report',N'Report CreateReport',0),
 (N'Report','post',N'/Report/Report/CreateFromDesigner',N'Report CreateFromDesigner',0),
 (N'Report','put',N'/Report/Report',N'Report UpdateReport',0),
 (N'Report','get',N'/Report/Report/{Guid}',N'Report GetReportById',1),
 (N'Report','get',N'/Report/Report/GetTableConfig/{reportId}',N'Report GetTableConfig',1),
 (N'Report','get',N'/Report/Report/GetQuery/{Guid}',N'Report GetQuery',1),
 (N'Report','get',N'/Report/Report/OutputDesign/{reportGuid}',N'Report GetOutputDesign',1),
 (N'Report','put',N'/Report/Report/OutputDesign',N'Report SaveOutputDesign',0),
 (N'Report','get',N'/Report/Report/OutputColumns/{reportGuid}',N'Report GetOutputColumns',1),
 (N'Report','get',N'/Report/Report/Designer/Catalogs',N'Report DesignerCatalogs',0),
 (N'Report','get',N'/Report/Report/Designer/Sources/{catalogGuid}',N'Report ReportDesignerSources',1),
 (N'Report','get',N'/Report/Report/Designer/SourceDescriptor/{sourceGuid}',N'Report ReportDesignerSourceDescriptor',1),
 (N'Report','get',N'/Report/Report/Designer/CustomQueries/Access',N'Report CustomQueryAccess',0),
 (N'Report','get',N'/Report/Report/Designer/CustomQueries/Catalog/{catalogGuid}',N'Report CustomQueryList',1),
 (N'Report','post',N'/Report/Report/Designer/CustomQueries/Analyze',N'Report CustomQueryAnalyze',0),
 (N'Report','post',N'/Report/Report/Designer/CustomQueries/Preview',N'Report CustomQueryPreview',0),
 (N'Report','post',N'/Report/Report/Designer/QueryReports/List',N'Report QueryDesignList',0),
 (N'Report','post',N'/Report/Report/Designer/QueryReports',N'Report QueryDesignCreate',0),
 (N'Report','post',N'/Report/Report/Designer/QueryReports/Read',N'Report QueryDesignRead',0),
 (N'Report','post',N'/Report/Report/Designer/QueryReports/Preview',N'Report QueryDesignPreview',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/Inspect',N'Report CompositionInspect',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/Verify',N'Report CompositionVerify',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/Preview',N'Report CompositionSample',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports',N'Report ComposedCreate',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/List',N'Report ComposedList',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/Open',N'Report ComposedOpen',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/Read',N'Report ComposedRead',0),
 (N'Report','post',N'/Report/Report/Designer/ComposedReports/SavedPreview',N'Report ComposedPreview',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/Targets',N'Report ParameterProfileTargets',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/Validate',N'Report ParameterProfileValidate',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles',N'Report ParameterProfileCreate',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/List',N'Report ParameterProfileList',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/Open',N'Report ParameterProfileOpen',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/Preview',N'Report ParameterProfilePreview',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/Options',N'Report ParameterProfileOptions',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/FkSuggestions',N'Report ParameterProfileFkSuggestions',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/SavedOptions',N'Report ParameterProfileSavedOptions',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/DependentOptions',N'Report ParameterProfileDependentOptions',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/QueryOptions',N'Report ParameterProfileQueryOptions',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/QuerySourceColumns',N'Report ParameterProfileQuerySourceColumns',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/QuerySourceInputs',N'Report ParameterProfileQuerySourceInputs',0),
 (N'Report','post',N'/Report/Report/Designer/ParameterProfiles/BoundQuerySourceColumns',N'Report ParameterProfileBoundQuerySourceColumns',0),
 (N'Report','post',N'/Report/Report/Designer/CustomQueries',N'Report CustomQueryCreate',0),
 (N'Report','get',N'/Report/Report/Designer/CustomQueries/{queryGuid}',N'Report CustomQueryRead',1),
 (N'Report','put',N'/Report/Report/Designer/CustomQueries',N'Report CustomQuerySave',0),
 (N'Report','get',N'/Report/Report/Designer/CustomQueries/{queryGuid}/History',N'Report CustomQueryHistory',2),
 (N'Report','get',N'/Report/Report/Designer/Output/{reportGuid}',N'Report DesignerGraph',1),
 (N'Report','get',N'/Report/Report/Designer/RelationFields/{reportGuid}/{targetGuid}',N'Report ReportDesignerRelationFields',3),
 (N'Report','post',N'/Report/Report/Designer/Relations',N'Report ReportDesignerRelationMutation',0),
 (N'Report','get',N'/Report/Report/Designer/RelatedSelection/{reportGuid}/{joinGuid}',N'Report ReportDesignerRelatedSelection',3),
 (N'Report','put',N'/Report/Report/Designer/RelatedSelection',N'Report ReportDesignerSaveRelatedSelection',0),
 (N'Report','get',N'/Report/Report/Designer/Settings/{reportGuid}',N'Report DesignerSettings',1),
 (N'Report','put',N'/Report/Report/Designer/Settings',N'Report SaveDesignerSettings',0),
 (N'Report','put',N'/Report/Report/Designer/Output',N'Report DesignerSave',0),
 (N'Report','get',N'/Report/Report/Designer/Paths/{reportGuid}/{targetGuid}',N'Report DesignerPaths',3),
 (N'Report','get',N'/Report/Report/Designer/Filters/{reportGuid}',N'Report DesignerFilters',1),
 (N'Report','put',N'/Report/Report/Designer/Filters',N'Report DesignerSaveFilters',0),
 (N'Report','put',N'/Report/Report/OutputColumns',N'Report SaveOutputColumns',0),
 (N'Report','post',N'/Report/Report/Preview/{reportGuid}',N'Report Preview',1),
 (N'Report','post',N'/Report/Report/Export/{reportGuid}/{format}',N'Report Export',3),
 (N'Report','post',N'/Report/Report/ExportPdfData/{reportGuid}',N'Report ExportPdfData',1),
 (N'Report','get',N'/Report/Report/ChartDesign/{reportGuid}',N'Report GetChartDesign',1),
 (N'Report','put',N'/Report/Report/ChartDesign',N'Report SaveChartDesign',0),
 (N'Report','get',N'/Report/Report/Charts/{reportGuid}',N'Report ReadCharts',1),
 (N'Report','post',N'/Report/Report/Charts/{reportGuid}',N'Report ReadFilteredCharts',1),
 (N'Report','get',N'/Report/Report/FilterDesign/{reportGuid}',N'Report GetFilterDesign',1),
 (N'Report','put',N'/Report/Report/FilterDesign',N'Report SaveFilterDesign',0),
 (N'Report','get',N'/Report/Report/Filters/{reportGuid}',N'Report GetRuntimeFilters',1),
 (N'Report','get',N'/Report/Report/Filters/{reportGuid}/{filterGuid}/Options',N'Report GetLookupOptions',5),
 (N'Report','post',N'/Report/Report/ChartPreview/{reportGuid}',N'Report PreviewChart',1),
 (N'Report','post',N'/Report/Report/GetQueryResult/{reportId}',N'Report GetQueryResult',1),
 (N'Report','delete',N'/Report/Report/{Guid}',N'Report DeleteReport',1),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/Capture',N'Report IndependentDraftCapture',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/Read',N'Report IndependentDraftRead',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/Discard',N'Report IndependentDraftDiscard',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/Validate',N'Report IndependentDraftValidate',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/Options',N'Report IndependentDraftOptions',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/QuerySourceInputs',N'Report IndependentDraftQuerySourceInputs',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/QuerySourceColumns',N'Report IndependentDraftQuerySourceColumns',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Draft/BoundQuerySourceColumns',N'Report IndependentDraftBoundQuerySourceColumns',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Create',N'Report IndependentReportCreate',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/List',N'Report IndependentReportList',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Definition',N'Report IndependentReportDefinition',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Options',N'Report IndependentReportOptions',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Preview',N'Report IndependentReportPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Pivot/Preview',N'Report IndependentPivotPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Pivot/AdvancedPreview',N'Report IndependentAdvancedPivotPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Pivot/Save',N'Report IndependentPivotSave',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Pivot/SavedPreview',N'Report IndependentSavedPivotPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Expressions/Catalog',N'Report IndependentExpressionCatalog',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Expressions/Validate',N'Report IndependentExpressionValidate',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Expressions/Preview',N'Report IndependentExpressionPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Expressions/Save',N'Report IndependentExpressionSave',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Expressions/SavedPreview',N'Report IndependentSavedExpressionPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Layout/Open',N'Report IndependentLayoutOpen',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Layout/Save',N'Report IndependentLayoutSave',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Layout/Visual/Save',N'Report IndependentVisualLayoutSave',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Layout/Preview',N'Report IndependentLayoutPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Print/Save',N'Report IndependentPrintSettingsSave',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Print/Fonts',N'Report IndependentPrintFontList',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Print/FontPreview',N'Report IndependentPrintFontPreview',0),
 (N'Report','post',N'/Report/Report/Designer/IndependentReports/Print/PdfPreview',N'Report IndependentPrintPdfPreview',0),
 (N'ReportField','get',N'/Report/ReportField/FindAll',N'Report ReportFieldFindAll',0),
 (N'ReportField','get',N'/Report/ReportField/GetByTable',N'Report GetByTable',0),
 (N'ReportField','post',N'/Report/ReportField/BindPaging',N'Report GetReportFieldWithPagination',0),
 (N'ReportField','post',N'/Report/ReportField',N'Report CreateReportField',0),
 (N'ReportField','put',N'/Report/ReportField',N'Report UpdateReportField',0),
 (N'ReportField','put',N'/Report/ReportField/UpdateIsActive',N'Report UpdateIsActive',0),
 (N'ReportField','put',N'/Report/ReportField/UpdateAllIsActive',N'Report UpdateAllIsActive',0),
 (N'ReportField','get',N'/Report/ReportField/{Guid}',N'Report GetReportFieldById',1),
 (N'ReportField','delete',N'/Report/ReportField/{Guid}',N'Report DeleteReportField',1),
 (N'ReportTable','get',N'/Report/ReportTable/FindAll',N'Report ReportTableFindAll',0),
 (N'ReportTable','get',N'/Report/ReportTable/ReportTableFindByReport',N'Report ReportTableFindByReport',0),
 (N'ReportTable','post',N'/Report/ReportTable/BindPaging',N'Report GetReportTableWithPagination',0),
 (N'ReportTable','post',N'/Report/ReportTable',N'Report CreateReportTable',0),
 (N'ReportTable','post',N'/Report/ReportTable/ReportTableInsertRelations',N'Report ReportTableInsertRelations',0),
 (N'ReportTable','put',N'/Report/ReportTable',N'Report UpdateReportTable',0),
 (N'ReportTable','put',N'/Report/ReportTable/UpdateParentTableAlias',N'Report UpdateParentTableAlias',0),
 (N'ReportTable','get',N'/Report/ReportTable/{Guid}',N'Report GetReportTableById',1),
 (N'ReportTable','delete',N'/Report/ReportTable/{Guid}',N'Report DeleteReportTable',1),
 (N'SqlDatabase','get',N'/Report/SqlDatabase/FindAll',N'Report SqlDatabaseFindAll',0),
 (N'SqlDatabase','get',N'/Report/SqlDatabase/Cmb',N'Report SqlDatabaseCmb',0),
 (N'SqlDatabase','post',N'/Report/SqlDatabase/BindPaging',N'Report GetSqlDatabaseWithPagination',0),
 (N'SqlDatabase','post',N'/Report/SqlDatabase',N'Report CreateSqlDatabase',0),
 (N'SqlDatabase','put',N'/Report/SqlDatabase',N'Report UpdateSqlDatabase',0),
 (N'SqlDatabase','get',N'/Report/SqlDatabase/{Guid}',N'Report GetSqlDatabaseById',1),
 (N'SqlDatabase','delete',N'/Report/SqlDatabase/{Guid}',N'Report DeleteSqlDatabase',1),
 (N'Table','get',N'/Report/Table/FindAll/{SqlDatabaseGUID}',N'Report TableFindAll',1),
 (N'Table','get',N'/Report/Table/DesignerSources/{SqlDatabaseGUID}',N'Report DesignerSources',1),
 (N'Table','get',N'/Report/Table/Cmb',N'Report TableCmb',0),
 (N'Table','post',N'/Report/Table/BindPaging',N'Report GetTableWithPagination',0),
 (N'Table','post',N'/Report/Table',N'Report CreateTable',0),
 (N'Table','put',N'/Report/Table',N'Report UpdateTable',0),
 (N'Table','get',N'/Report/Table/{Guid}',N'Report GetTableById',1),
 (N'Table','delete',N'/Report/Table/{Guid}',N'Report DeleteTable',1),
 (N'Table','get',N'/Report/Table/InspectSource',N'Report InspectSource',0),
 (N'TableRelation','get',N'/Report/TableRelation/FindAll',N'Report TableRelationFindAll',0),
 (N'TableRelation','get',N'/Report/TableRelation/TableRelationGetRelations',N'Report TableRelationGetRelations',0),
 (N'TableRelation','post',N'/Report/TableRelation/BindPaging',N'Report GetTableRelationWithPagination',0),
 (N'TableRelation','post',N'/Report/TableRelation',N'Report CreateTableRelation',0),
 (N'TableRelation','put',N'/Report/TableRelation',N'Report UpdateTableRelation',0),
 (N'TableRelation','get',N'/Report/TableRelation/{Guid}',N'Report GetTableRelationById',1),
 (N'TableRelation','delete',N'/Report/TableRelation/{Guid}',N'Report DeleteTableRelation',1);

-- Exact Angular route patterns used by AuthGuard; dynamic pages are hidden from sidebar.
DECLARE @MenuSpec table (Seq int PRIMARY KEY, Route nvarchar(256) UNIQUE, ParentRoute nvarchar(256) NULL,
 Label nvarchar(256), Icon nvarchar(256), Visible bit, ScopeCode varchar(20), MenuGUID uniqueidentifier NULL);
INSERT @MenuSpec (Seq,Route,ParentRoute,Label,Icon,Visible,ScopeCode) VALUES
 (1,N'/Report',NULL,N'گزارش‌ساز',N'pi pi-chart-bar',1,'root'),
 (2,N'/Report/Dashboard',N'/Report',N'داشبورد',N'pi pi-home',1,'dashboard'),
 (3,N'/Report/Databases',N'/Report',N'منابع اطلاعاتی',N'pi pi-database',1,'sources'),
 (4,N'/Report/Databases/Create',N'/Report/Databases',N'ثبت منبع',N'pi pi-plus',0,'sources'),
 (5,N'/Report/Databases/Change/:SqlDatabaseGUID',N'/Report/Databases',N'ویرایش منبع',N'pi pi-pencil',0,'sources'),
 (6,N'/Report/Databases/:SqlDatabaseGUID/Tables',N'/Report/Databases',N'جدول‌ها',N'pi pi-table',0,'sources'),
 (7,N'/Report/Databases/:SqlDatabaseGUID/Tables/Create',N'/Report/Databases/:SqlDatabaseGUID/Tables',N'ثبت جدول',N'pi pi-plus',0,'sources'),
 (8,N'/Report/Databases/:SqlDatabaseGUID/Tables/Change/:TableGUID',N'/Report/Databases/:SqlDatabaseGUID/Tables',N'ویرایش جدول',N'pi pi-pencil',0,'sources'),
 (9,N'/Report/Databases/:SqlDatabaseGUID/Tables/:TableGUID/Fields',N'/Report/Databases/:SqlDatabaseGUID/Tables',N'فیلدها',N'pi pi-list',0,'sources'),
 (10,N'/Report/Databases/:SqlDatabaseGUID/Tables/:TableGUID/Fields/Create',N'/Report/Databases/:SqlDatabaseGUID/Tables/:TableGUID/Fields',N'ثبت فیلد',N'pi pi-plus',0,'sources'),
 (11,N'/Report/Databases/:SqlDatabaseGUID/Tables/:TableGUID/Fields/Change/:FieldGUID',N'/Report/Databases/:SqlDatabaseGUID/Tables/:TableGUID/Fields',N'ویرایش فیلد',N'pi pi-pencil',0,'sources'),
 (12,N'/Report/Reports',N'/Report',N'گزارش‌ها',N'pi pi-file',1,'reports'),
 (13,N'/Report/Reports/Create',N'/Report/Reports',N'ثبت گزارش',N'pi pi-plus',0,'reports'),
 (14,N'/Report/Reports/Change/:ReportGUID',N'/Report/Reports',N'ویرایش گزارش',N'pi pi-pencil',0,'reports'),
 (15,N'/Report/Reports/Result/:ReportGUID',N'/Report/Reports',N'نتیجه گزارش',N'pi pi-chart-line',0,'reports'),
 (16,N'/Report/CreateReport',N'/Report',N'دیزاینر گزارش',N'pi pi-sitemap',1,'designer'),
 (17,N'/Report/CreateReport/:ReportGUID',N'/Report/CreateReport',N'ویرایش طراحی',N'pi pi-pencil',0,'designer'),
 (18,N'/Report/SourceRelations',N'/Report',N'ارتباط منابع',N'pi pi-share-alt',1,'relations'),
 (19,N'/Report/FieldPermissions',N'/Report',N'دسترسی فیلدها',N'pi pi-lock',1,'permissions'),
 (20,N'/Report/ReportCategories',N'/Report',N'دسته‌بندی گزارش‌ها',N'pi pi-folder',1,'categories'),
 (21,N'/Report/ReportCategories/Create',N'/Report/ReportCategories',N'ثبت دسته‌بندی',N'pi pi-plus',0,'categories'),
 (22,N'/Report/ReportCategories/Change/:CategoryGUID',N'/Report/ReportCategories',N'ویرایش دسته‌بندی',N'pi pi-pencil',0,'categories'),
 (23,N'/Report/CustomPrintFonts',N'/Report',N'فونت‌های چاپ',N'pi pi-palette',1,'fonts');

IF ISNULL(@Apply,0)<>1
BEGIN
  SELECT DB_NAME() AS CurrentDatabase, COUNT(*) AS ReportApiCount FROM @ApiSpec;
  SELECT Seq,Route,ParentRoute,Label,Visible FROM @MenuSpec ORDER BY Seq;
  SELECT [Method],ApiPath,Family,Title FROM @ApiSpec ORDER BY Family,ApiPath,[Method];
  -- Discovery only: never query passwords, tokens or personal data.
  IF OBJECT_ID(N'dbo.SubSystem',N'U') IS NOT NULL SELECT GUID,Name,Host,Port,Active FROM dbo.SubSystem;
  IF OBJECT_ID(N'dbo.Role',N'U') IS NOT NULL SELECT GUID,Name,Gkey,OrgLocationGUID FROM dbo.[Role] WHERE IsDelete=0;
  IF OBJECT_ID(N'dbo.OrgLocation',N'U') IS NOT NULL SELECT GUID,Name FROM dbo.OrgLocation WHERE IsDelete=0;
  SELECT @UserGUID AS RequestedUserGUID,COALESCE(@MembershipOrgGUID,@RoleOrgGUID) AS RequestedMembershipOrgGUID,
         @MembershipExpiresAt AS RequestedExpiry;
  IF @UserGUID IS NOT NULL AND OBJECT_ID(N'dbo.[User]',N'U') IS NOT NULL
    SELECT GUID,IsDelete,Blocked FROM dbo.[User] WHERE GUID=@UserGUID;
  RETURN;
END;

IF NULLIF(@ExpectedDatabase,N'') IS NULL OR DB_NAME()<>@ExpectedDatabase THROW 51000,'Select and confirm the actual Identity database.',1;
IF ISNULL(@ConfirmLiveSwagger,0)<>1 THROW 51001,'Validate the 176 live Report API routes against the manifest first.',1;
IF @AuditUserGUID IS NULL OR @ReportSubsystemGUID IS NULL THROW 51002,'Set actual audit user and Report subsystem GUIDs.',1;
IF @RoleOrgGUID IS NULL AND ISNULL(@AllowGlobalRole,0)<>1 THROW 51003,'Set organization or explicitly approve a global role.',1;
IF @UserGUID IS NOT NULL
BEGIN
 SET @MembershipOrgGUID=COALESCE(@MembershipOrgGUID,@RoleOrgGUID);
 IF @MembershipOrgGUID IS NULL OR (@RoleOrgGUID IS NOT NULL AND @MembershipOrgGUID<>@RoleOrgGUID)
   THROW 51026,'Membership needs a real organization matching the scoped role.',1;
 IF OBJECT_ID(N'dbo.UserRole',N'U') IS NULL OR EXISTS(
   SELECT 1 FROM sys.identity_columns WHERE object_id=OBJECT_ID(N'dbo.UserRole') AND name=N'Gkey')
   THROW 51027,'Unexpected UserRole schema; review the deployed Identity before assigning membership.',1;
END;
IF @ReportSubsystemGUID='41e8f63b-ac36-44bb-9bae-2d3355b1b743' THROW 51004,'Do not register Report APIs under the Identity subsystem.',1;
IF EXISTS(SELECT 1 FROM (VALUES(N'Role'),(N'RoleAccess'),(N'Menu'),(N'MenuApi'),(N'Api'),(N'SubSystem'),(N'User'),(N'OrgLocation')) v(n)
 WHERE OBJECT_ID(N'dbo.'+QUOTENAME(v.n),N'U') IS NULL) THROW 51005,'Identity does not match HEMO-ASD dbo schema; no changes made.',1;
IF EXISTS(SELECT 1 FROM sys.identity_columns WHERE object_id IN(OBJECT_ID(N'dbo.Role'),OBJECT_ID(N'dbo.Menu'),OBJECT_ID(N'dbo.RoleAccess')) AND name=N'Gkey')
 THROW 51006,'Unexpected identity Gkey definition; review schema before applying.',1;

DECLARE @Now datetime2=SYSUTCDATETIME(), @IP nvarchar(256)=N'SQL-SEED', @RootRole uniqueidentifier,
 @RolePath nvarchar(128), @RoleLevel int, @RoleGUID uniqueidentifier, @RoleGkey int,
 @RoleMarker nvarchar(256)=N'REPORT-ADMIN:'+COALESCE(CONVERT(nvarchar(36),@RoleOrgGUID),N'GLOBAL'),
 @LockResult int, @MaxRole int, @MaxMenu int, @MaxAccess int, @LockCount bigint,
 @MaxMembership bigint, @MembershipGUID uniqueidentifier, @MembershipGkey bigint,
 @MembershipSign nvarchar(64), @MembershipSignInput nvarchar(max), @ActualMembershipExpiry datetime2(7),
 @MembershipCreated bit=0;
BEGIN TRY
 BEGIN TRAN;
 EXEC @LockResult=sys.sp_getapplock @Resource=N'REPORT-IDENTITY-ADMIN-SEED',@LockMode=N'Exclusive',@LockOwner=N'Transaction',@LockTimeout=10000;
 IF @LockResult<0 THROW 51007,'Could not acquire seed lock.',1;
 -- HEMO generates Gkey using MAX+1. Block competing IAM writers explicitly.
 SELECT @MaxRole=ISNULL(MAX(Gkey),0) FROM dbo.[Role] WITH(TABLOCKX,HOLDLOCK);
 SELECT @MaxMenu=ISNULL(MAX(Gkey),0) FROM dbo.Menu WITH(TABLOCKX,HOLDLOCK);
 SELECT @MaxAccess=ISNULL(MAX(Gkey),0) FROM dbo.RoleAccess WITH(TABLOCKX,HOLDLOCK);
 SELECT @LockCount=COUNT_BIG(*) FROM dbo.Api WITH(TABLOCKX,HOLDLOCK);
 SELECT @LockCount=COUNT_BIG(*) FROM dbo.MenuApi WITH(TABLOCKX,HOLDLOCK);
 SELECT @LockCount=COUNT_BIG(*) FROM dbo.SubSystem WITH(TABLOCKX,HOLDLOCK);
 -- Existing Identity has a process-local UserRole Gkey cache. The operator must stop
 -- Identity writers before Apply=1 and restart all Identity instances afterwards.
 IF @UserGUID IS NOT NULL
 BEGIN
  SELECT @MaxMembership=ISNULL(MAX(Gkey),0) FROM dbo.UserRole WITH(TABLOCKX,HOLDLOCK);
  IF NOT EXISTS(SELECT 1 FROM dbo.[User] WHERE GUID=@UserGUID AND IsDelete=0 AND Blocked=0)
   THROW 51028,'Target user is missing, deleted or blocked; no account was changed.',1;
  IF NOT EXISTS(SELECT 1 FROM dbo.OrgLocation WHERE GUID=@MembershipOrgGUID AND IsDelete=0)
   THROW 51029,'Target membership organization is missing or deleted.',1;
 END;

 IF NOT EXISTS(SELECT 1 FROM dbo.[User] WHERE GUID=@AuditUserGUID AND IsDelete=0) THROW 51008,'Audit user is missing or deleted.',1;
 IF @RoleOrgGUID IS NOT NULL AND NOT EXISTS(SELECT 1 FROM dbo.OrgLocation WHERE GUID=@RoleOrgGUID AND IsDelete=0) THROW 51009,'Organization not found.',1;
 SELECT @RootRole=GUID,@RolePath=Path,@RoleLevel=Level FROM dbo.[Role] WHERE Gkey=1 AND IsDelete=0;
 IF @RootRole IS NULL OR @RolePath<>N'/1/' OR @RoleLevel<>1 OR @MaxRole<2 THROW 51010,'Existing Identity root and reserved role must be initialized first.',1;
 IF NOT EXISTS(SELECT 1 FROM dbo.SubSystem WHERE GUID=@ReportSubsystemGUID)
 BEGIN
  IF @CreateSubsystem<>1 OR @ReportHost=N'' OR @ReportHost LIKE N'%/%' OR @ReportHost LIKE N'%:%' OR @ReportPort NOT BETWEEN 1 AND 65535
   THROW 51011,'Register a dedicated Report subsystem or explicitly configure its host/port.',1;
  INSERT dbo.SubSystem(GUID,Created,ConvertID,Name,Host,Port,Active,StartTime,EndTime)
    VALUES(@ReportSubsystemGUID,@Now,N'REPORT-SUBSYSTEM',N'گزارش‌ساز',@ReportHost,@ReportPort,1,NULL,NULL);
 END;
 IF NOT EXISTS(SELECT 1 FROM dbo.SubSystem WHERE GUID=@ReportSubsystemGUID AND Active=1)
    THROW 51012,'Report subsystem is inactive.',1;

 -- Reuse only the role created by this seed; no accidental elevation of an existing same-name role.
 IF (SELECT COUNT(*) FROM dbo.[Role] WHERE ConvertID=@RoleMarker)>1 THROW 51013,'Duplicate role seed marker.',1;
 SELECT @RoleGUID=GUID,@RoleGkey=Gkey FROM dbo.[Role] WHERE ConvertID=@RoleMarker;
 IF @RoleGUID IS NULL
 BEGIN
  IF EXISTS(SELECT 1 FROM dbo.[Role] WHERE Name=@RoleName AND (OrgLocationGUID=@RoleOrgGUID OR (OrgLocationGUID IS NULL AND @RoleOrgGUID IS NULL)))
    THROW 51014,'A same-name existing role needs manual review; no role overwritten.',1;
  SET @RoleGUID=NEWID(); SET @RoleGkey=@MaxRole+1;
  INSERT dbo.[Role](GUID,Created,ConvertID,CreatedBy,CreatedByIP,LastModified,LastModifiedBy,LastModifiedByIP,
     IsDelete,OrgLocationTypeGUID,PRoleGUID,Name,OrgLocationGUID,Path,Gkey,Level)
    VALUES(@RoleGUID,@Now,@RoleMarker,@AuditUserGUID,@IP,@Now,@AuditUserGUID,@IP,0,NULL,@RootRole,@RoleName,@RoleOrgGUID,
      @RolePath+CONVERT(nvarchar(12),@RoleGkey)+N'/',@RoleGkey,@RoleLevel+1);
 END;
 IF NOT EXISTS(SELECT 1 FROM dbo.[Role] WHERE GUID=@RoleGUID AND IsDelete=0 AND Gkey>2 AND PRoleGUID=@RootRole
       AND (OrgLocationGUID=@RoleOrgGUID OR (OrgLocationGUID IS NULL AND @RoleOrgGUID IS NULL)))
  THROW 51015,'Seed role is deleted, reserved, or has unexpected scope.',1;

 DECLARE @Seq int=1,@Route nvarchar(256),@ParentRoute nvarchar(256),@Label nvarchar(256),@Icon nvarchar(256),@Visible bit,
  @MenuGUID uniqueidentifier,@ParentGUID uniqueidentifier,@ParentPath nvarchar(128),@ParentLevel int,@Gorder int;
 WHILE @Seq<=(SELECT MAX(Seq) FROM @MenuSpec)
 BEGIN
  SELECT @Route=Route,@ParentRoute=ParentRoute,@Label=Label,@Icon=Icon,@Visible=Visible FROM @MenuSpec WHERE Seq=@Seq;
  SET @MenuGUID=NULL; SET @ParentGUID=NULL; SET @ParentPath=N'/'; SET @ParentLevel=0;
  IF @ParentRoute IS NOT NULL
  BEGIN
   SELECT @ParentGUID=MenuGUID FROM @MenuSpec WHERE Route=@ParentRoute;
   SELECT @ParentPath=Path,@ParentLevel=Level FROM dbo.Menu WHERE GUID=@ParentGUID;
   IF @ParentGUID IS NULL OR @ParentPath IS NULL THROW 51016,'Missing menu parent.',1;
  END;
  IF (SELECT COUNT(*) FROM dbo.Menu WHERE LOWER(routerLink)=LOWER(@Route))>1 THROW 51017,'Duplicate existing route.',1;
  SELECT @MenuGUID=GUID FROM dbo.Menu WHERE LOWER(routerLink)=LOWER(@Route);
  IF @MenuGUID IS NULL
  BEGIN
   SET @MaxMenu=@MaxMenu+1; SET @MenuGUID=NEWID();
   SELECT @Gorder=ISNULL(MAX(Gorder),0)+1 FROM dbo.Menu WHERE PMenuGUID=@ParentGUID OR (PMenuGUID IS NULL AND @ParentGUID IS NULL);
   INSERT dbo.Menu(GUID,Created,ConvertID,PMenuGUID,label,icon,routerLink,Gorder,ShowInMenu,IsPublic,Path,Level,Gkey)
   VALUES(@MenuGUID,@Now,N'REPORT-ADMIN:'+@Route,@ParentGUID,@Label,@Icon,@Route,@Gorder,@Visible,0,
      @ParentPath+CONVERT(nvarchar(12),@MaxMenu)+N'/',@ParentLevel+1,@MaxMenu);
  END;
  IF NOT EXISTS(SELECT 1 FROM dbo.Menu WHERE GUID=@MenuGUID
       AND routerLink COLLATE Latin1_General_100_BIN2=@Route COLLATE Latin1_General_100_BIN2
       AND IsPublic=0 AND ShowInMenu=@Visible AND (PMenuGUID=@ParentGUID OR (PMenuGUID IS NULL AND @ParentGUID IS NULL))
       AND Path=@ParentPath+CONVERT(nvarchar(12),Gkey)+N'/' AND Level=@ParentLevel+1)
     THROW 51018,'Existing Report menu has unexpected visibility, spelling, or hierarchy; review manually.',1;
  UPDATE @MenuSpec SET MenuGUID=@MenuGUID WHERE Seq=@Seq;
  SET @Seq+=1;
 END;

 -- Ocelot uses relative priority (fixed segments before parameters). Match a consistent existing
 -- Report priority baseline if routes were already imported; otherwise use 10000.
 DECLARE @PriorityBase int=10000,@MinBase int,@MaxBase int;
 IF EXISTS(SELECT 1 FROM @ApiSpec e JOIN dbo.Api a ON LOWER(a.UpstreamPathTemplate)=LOWER(e.ApiPath)
   AND LOWER(a.APITypeName)=e.Method WHERE a.SubSystemGUID<>@ReportSubsystemGUID)
    THROW 51019,'Report route already exists under a different subsystem.',1;
 IF EXISTS(SELECT 1 FROM @ApiSpec e JOIN dbo.Api a ON a.SubSystemGUID=@ReportSubsystemGUID
   AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath)
   GROUP BY e.Method,e.ApiPath HAVING COUNT(*)>1) THROW 51020,'Duplicate existing API route.',1;
 IF EXISTS(SELECT 1 FROM @ApiSpec e JOIN dbo.Api a ON a.SubSystemGUID=@ReportSubsystemGUID AND LOWER(a.APITypeName)=e.Method
   AND (LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath) OR LOWER(a.UpstreamPathTemplate)=LOWER(e.ApiPath))
   WHERE a.IsDelete=1 OR a.Active=0 OR a.IsPublic=1 OR LOWER(a.DownstreamPathTemplate)<>LOWER(e.ApiPath)
   OR LOWER(a.UpstreamPathTemplate)<>LOWER(e.ApiPath))
  THROW 51021,'Existing API is inactive, deleted, public, or has a different gateway mapping.',1;
 SELECT @MinBase=MIN(a.Priority+e.Score),@MaxBase=MAX(a.Priority+e.Score) FROM @ApiSpec e JOIN dbo.Api a
   ON a.SubSystemGUID=@ReportSubsystemGUID AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath);
 IF @MinBase IS NOT NULL AND @MinBase<>@MaxBase AND EXISTS(SELECT 1 FROM @ApiSpec e WHERE NOT EXISTS(
  SELECT 1 FROM dbo.Api a WHERE a.SubSystemGUID=@ReportSubsystemGUID AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath)))
  THROW 51022,'Mixed existing gateway priorities: import/review exact Swagger routes before seeding missing APIs.',1;
 SET @PriorityBase=ISNULL(@MinBase,@PriorityBase);

 INSERT dbo.Api(GUID,Created,ConvertID,CreatedBy,CreatedByIP,LastModified,LastModifiedBy,LastModifiedByIP,IsDelete,
  DownstreamPathTemplate,UpstreamPathTemplate,IsPublic,Priority,SubSystemGUID,APITypeName,Active,Title,
  Internet,Intranet,LogData,Sensitive,LogRequestHeaders,LogResponseHeaders,LogRequestBody,LogResponseBody,EnableRateLimiting,Period,[Limit])
 SELECT NEWID(),@Now,N'REPORT-ADMIN-API',@AuditUserGUID,@IP,@Now,@AuditUserGUID,@IP,0,
  e.ApiPath,e.ApiPath,0,@PriorityBase-e.Score,@ReportSubsystemGUID,e.Method,1,e.Title,
  0,1,0,NULL,0,0,0,0,0,NULL,NULL
 FROM @ApiSpec e WHERE NOT EXISTS(SELECT 1 FROM dbo.Api a WHERE a.SubSystemGUID=@ReportSubsystemGUID
  AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath));

 DECLARE @Links table(MenuGUID uniqueidentifier,ApiGUID uniqueidentifier,PRIMARY KEY(MenuGUID,ApiGUID));
 INSERT @Links SELECT DISTINCT m.MenuGUID,a.GUID FROM @MenuSpec m CROSS JOIN @ApiSpec e JOIN dbo.Api a
 ON a.SubSystemGUID=@ReportSubsystemGUID AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath)
 WHERE
 (m.ScopeCode='dashboard' AND e.ApiPath=N'/Report/Report/FindAll') OR
 (m.ScopeCode='sources' AND e.Family IN('SqlDatabase','Table','Field','TableRelation')) OR
 (m.ScopeCode IN('reports','designer') AND e.Family IN('Report','ReportCategory','ReportTable','ReportField','ConditionGroup','Operator','SqlDatabase','Table','Field','TableRelation')) OR
 (m.ScopeCode='relations' AND e.Family IN('SqlDatabase','Table','Field','TableRelation')) OR
 (m.ScopeCode='permissions' AND e.Family IN('Permission','SqlDatabase','Table','Field','ReportCategory')) OR
 (m.ScopeCode='categories' AND e.Family='ReportCategory') OR
 (m.ScopeCode='fonts' AND e.Family='CustomPrintFonts');

 IF @GrantIdentityRoleRead=1
 BEGIN
  DECLARE @IdentityRoleRead uniqueidentifier;
  IF (SELECT COUNT(*) FROM dbo.Api WHERE SubSystemGUID='41e8f63b-ac36-44bb-9bae-2d3355b1b743'
       AND LOWER(APITypeName)='get' AND LOWER(DownstreamPathTemplate)=N'/identity/role/findall' AND IsDelete=0 AND Active=1 AND IsPublic=0)<>1
   THROW 51023,'Existing private Identity GET Role/FindAll not found; review shared Identity policy or set GrantIdentityRoleRead=0.',1;
  SELECT @IdentityRoleRead=GUID FROM dbo.Api WHERE SubSystemGUID='41e8f63b-ac36-44bb-9bae-2d3355b1b743'
   AND LOWER(APITypeName)='get' AND LOWER(DownstreamPathTemplate)=N'/identity/role/findall' AND IsDelete=0 AND Active=1 AND IsPublic=0;
  INSERT @Links SELECT MenuGUID,@IdentityRoleRead FROM @MenuSpec WHERE ScopeCode='permissions';
 END;
 IF EXISTS(SELECT 1 FROM @ApiSpec e WHERE NOT EXISTS(SELECT 1 FROM @Links l JOIN dbo.Api a ON a.GUID=l.ApiGUID
    WHERE a.SubSystemGUID=@ReportSubsystemGUID AND LOWER(a.APITypeName)=e.Method AND LOWER(a.DownstreamPathTemplate)=LOWER(e.ApiPath)))
   THROW 51024,'An API is missing its menu grant.',1;
 IF EXISTS(SELECT 1 FROM @Links l JOIN dbo.RoleAccess r ON r.RoleGUID=@RoleGUID AND r.MenuGUID=l.MenuGUID AND r.ApiGUID=l.ApiGUID
    WHERE r.IsDelete=1) THROW 51025,'A previously revoked explicit grant exists; confirm manually rather than silently restoring it.',1;

 INSERT dbo.MenuApi(GUID,Created,ConvertID,MenuGUID,ApiGUID)
 SELECT NEWID(),@Now,N'REPORT-ADMIN-MENUAPI',l.MenuGUID,l.ApiGUID FROM @Links l
 WHERE NOT EXISTS(SELECT 1 FROM dbo.MenuApi x WHERE x.MenuGUID=l.MenuGUID AND x.ApiGUID=l.ApiGUID);

 ;WITH Missing AS (
 SELECT l.MenuGUID,l.ApiGUID,ROW_NUMBER() OVER(ORDER BY l.MenuGUID,l.ApiGUID) AS rn FROM @Links l
 WHERE NOT EXISTS(SELECT 1 FROM dbo.RoleAccess r WHERE r.RoleGUID=@RoleGUID AND r.MenuGUID=l.MenuGUID AND r.ApiGUID=l.ApiGUID AND r.IsDelete=0)
 )
 INSERT dbo.RoleAccess(GUID,Created,ConvertID,CreatedBy,CreatedByIP,LastModified,LastModifiedBy,LastModifiedByIP,IsDelete,
  MenuGUID,RoleGUID,ApiGUID,PRoleAccessGUID,OrglocationPackageGUID,Path,Level,Gkey)
 SELECT NEWID(),@Now,N'REPORT-ADMIN-GRANT',@AuditUserGUID,@IP,@Now,@AuditUserGUID,@IP,0,
  MenuGUID,@RoleGUID,ApiGUID,NULL,NULL,N'/'+CONVERT(nvarchar(12),@MaxAccess+rn)+N'/',1,@MaxAccess+rn FROM Missing;

 -- Assign this Report Admin role to precisely the selected existing user and organization.
 -- Never revive a deleted or expired assignment without explicit Identity workflow review.
 IF @UserGUID IS NOT NULL
 BEGIN
  IF (SELECT COUNT(*) FROM dbo.UserRole
      WHERE UserGUID=@UserGUID AND RoleGUID=@RoleGUID AND OrgLocationGUID=@MembershipOrgGUID AND IsDelete=0)>1
    THROW 51030,'Duplicate active UserRole rows need manual review.',1;
  SELECT @MembershipGUID=GUID,@MembershipGkey=Gkey,@ActualMembershipExpiry=ExpireDate
   FROM dbo.UserRole WHERE UserGUID=@UserGUID AND RoleGUID=@RoleGUID AND OrgLocationGUID=@MembershipOrgGUID AND IsDelete=0;
  IF @MembershipGUID IS NOT NULL
  BEGIN
   IF @ActualMembershipExpiry<=SYSDATETIME()
    THROW 51031,'Existing membership expired; renew it through the authorized Identity workflow.',1;
   -- Existing valid membership is left intact even if the script is re-run.
  END
  ELSE
  BEGIN
   IF EXISTS(SELECT 1 FROM dbo.UserRole
     WHERE UserGUID=@UserGUID AND RoleGUID=@RoleGUID AND OrgLocationGUID=@MembershipOrgGUID AND IsDelete=1)
    THROW 51032,'Previously revoked membership exists; review/restore explicitly using Identity.',1;
   IF NULLIF(@UserRoleSignSuffix,N'') IS NULL OR NULLIF(@IdentitySigningCulture,N'') IS NULL
    THROW 51033,'New membership requires the real Identity UserRole signing suffix via private session and its culture.',1;
   -- Fail closed unless the deployed Identity signature and culture can reproduce at
   -- least one existing active signed membership. SQL FORMAT uses .NET culture; SQL Server
   -- 2019+ UTF-8 collation is required to match the Identity UTF8 hashing contract.
   IF NOT EXISTS(
    SELECT 1 FROM (
      SELECT TOP (64) GUID,UserGUID,RoleGUID,OrgLocationGUID,ExpireDate,Gkey,Sign
      FROM dbo.UserRole WHERE IsDelete=0 AND Sign IS NOT NULL AND ExpireDate>SYSDATETIME()
      ORDER BY Gkey DESC
    ) u
    CROSS APPLY (VALUES(
      LOWER(CONVERT(nvarchar(36),u.GUID))+LOWER(CONVERT(nvarchar(36),u.UserGUID))+
      LOWER(CONVERT(nvarchar(36),u.RoleGUID))+LOWER(CONVERT(nvarchar(36),u.OrgLocationGUID))+
      FORMAT(u.ExpireDate,'G',@IdentitySigningCulture)+CONVERT(nvarchar(30),u.Gkey)+@UserRoleSignSuffix
    )) p(SignInput)
    WHERE u.Sign COLLATE Latin1_General_100_BIN2 =
      LOWER(CONVERT(varchar(64),HASHBYTES('SHA2_256',
         CONVERT(varchar(max),CONVERT(nvarchar(max),p.SignInput) COLLATE Latin1_General_100_BIN2_UTF8)),2))
         COLLATE Latin1_General_100_BIN2
   ) THROW 51034,'Cannot verify the deployed UserRole signing contract/culture; no changes committed.',1;
   IF @MaxMembership>=9223372036854775805 THROW 51035,'UserRole Gkey range exhausted.',1;
   SET @MembershipGUID=NEWID();
   -- HEMO OnAdd uses a process-local allocator with two increments when initialized.
   SET @MembershipGkey=@MaxMembership+2;
   SET @ActualMembershipExpiry=COALESCE(@MembershipExpiresAt,CONVERT(datetime2(0),DATEADD(year,1,SYSDATETIME())));
   IF @ActualMembershipExpiry<=SYSDATETIME() THROW 51036,'Membership expiry must be in the future.',1;
   SET @MembershipSignInput=LOWER(CONVERT(nvarchar(36),@MembershipGUID))+LOWER(CONVERT(nvarchar(36),@UserGUID))+
    LOWER(CONVERT(nvarchar(36),@RoleGUID))+LOWER(CONVERT(nvarchar(36),@MembershipOrgGUID))+
    FORMAT(@ActualMembershipExpiry,'G',@IdentitySigningCulture)+CONVERT(nvarchar(30),@MembershipGkey)+@UserRoleSignSuffix;
   SET @MembershipSign=LOWER(CONVERT(varchar(64),HASHBYTES('SHA2_256',
     CONVERT(varchar(max),@MembershipSignInput COLLATE Latin1_General_100_BIN2_UTF8)),2));
   IF @MembershipSign IS NULL OR LEN(@MembershipSign)<>64 THROW 51037,'Could not produce the verified Identity membership signature.',1;

   INSERT dbo.UserRole(GUID,Created,ConvertID,CreatedBy,CreatedByIP,LastModified,LastModifiedBy,LastModifiedByIP,
     IsDelete,UserGUID,RoleGUID,OrgLocationGUID,ExpireDate,Gkey,Sign)
    VALUES(@MembershipGUID,@Now,N'REPORT-ADMIN-MEMBERSHIP',@AuditUserGUID,@IP,@Now,@AuditUserGUID,@IP,0,
       @UserGUID,@RoleGUID,@MembershipOrgGUID,@ActualMembershipExpiry,@MembershipGkey,@MembershipSign);
   -- Re-evaluate the exact persisted values (date type/precision may vary across Identity schemas).
   IF NOT EXISTS(SELECT 1 FROM dbo.UserRole u WHERE u.GUID=@MembershipGUID AND u.IsDelete=0 AND
    u.Sign COLLATE Latin1_General_100_BIN2=LOWER(CONVERT(varchar(64),HASHBYTES('SHA2_256',
    CONVERT(varchar(max),CONVERT(nvarchar(max),LOWER(CONVERT(nvarchar(36),u.GUID))+
      LOWER(CONVERT(nvarchar(36),u.UserGUID))+LOWER(CONVERT(nvarchar(36),u.RoleGUID))+
      LOWER(CONVERT(nvarchar(36),u.OrgLocationGUID))+FORMAT(u.ExpireDate,'G',@IdentitySigningCulture)+
      CONVERT(nvarchar(30),u.Gkey)+@UserRoleSignSuffix) COLLATE Latin1_General_100_BIN2_UTF8)),2))
      COLLATE Latin1_General_100_BIN2)
    THROW 51038,'Persisted membership signature does not match; rolled back.',1;
   SET @MembershipSignInput=NULL; SET @MembershipSign=NULL; SET @MembershipCreated=1;
  END;
 END;

 COMMIT;
 SELECT @UserGUID AS AssignedUserGUID,@MembershipGUID AS UserRoleGUID,@MembershipGkey AS UserRoleGkey,
  @MembershipOrgGUID AS MembershipOrganizationGUID,@ActualMembershipExpiry AS MembershipExpiresAt,@MembershipCreated AS MembershipCreated;
 SELECT @RoleGUID AS ReportAdminRoleGUID,@RoleGkey AS RoleGkey,@RoleOrgGUID AS OrganizationGUID,
       @ReportSubsystemGUID AS ReportSubsystemGUID,(SELECT COUNT(*) FROM @ApiSpec) AS ReportApiCount,
       (SELECT COUNT(*) FROM @MenuSpec) AS MenuCountIncludingRoot,(SELECT COUNT(*) FROM @Links) AS ExpectedExplicitGrantCount;
 SELECT m.Route,a.APITypeName,a.UpstreamPathTemplate,a.Internet,a.Intranet FROM @Links l
 JOIN @MenuSpec m ON m.MenuGUID=l.MenuGUID JOIN dbo.Api a ON a.GUID=l.ApiGUID ORDER BY m.Seq,a.UpstreamPathTemplate,a.APITypeName;
 -- Surface previous grants on this role that are NOT managed by this seed; no automatic deletion.
 SELECT r.GUID,m.routerLink,a.UpstreamPathTemplate,a.APITypeName FROM dbo.RoleAccess r
 JOIN dbo.Menu m ON m.GUID=r.MenuGUID LEFT JOIN dbo.Api a ON a.GUID=r.ApiGUID
 WHERE r.RoleGUID=@RoleGUID AND r.IsDelete=0 AND NOT EXISTS(SELECT 1 FROM @Links l WHERE l.MenuGUID=r.MenuGUID AND l.ApiGUID=r.ApiGUID);
END TRY
BEGIN CATCH
 IF XACT_STATE()<>0 ROLLBACK;
 THROW;
END CATCH;
