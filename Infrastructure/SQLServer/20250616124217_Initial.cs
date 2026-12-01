using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.SQLServer
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "SqlDatabase",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    FaName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    EnName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    LastModified = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastModifiedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Deleted = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    IsDelete = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SqlDatabase", x => x.GUID);
                });

            migrationBuilder.CreateTable(
                name: "Table",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SqlDatabaseGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    EnName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    KeyName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Schema = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    LastModified = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastModifiedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Deleted = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    IsDelete = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Table", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_Table_SqlDatabase_SqlDatabaseGUID",
                        column: x => x.SqlDatabaseGUID,
                        principalTable: "SqlDatabase",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Field",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    TableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    EnName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    FieldType = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    LastModified = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastModifiedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Deleted = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    IsDelete = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Field", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_Field_Table_TableGUID",
                        column: x => x.TableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Report",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    TargetTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Report", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_Report_Table_TargetTableGUID",
                        column: x => x.TargetTableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "TableRelation",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SrcTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    DestTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    SrcKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    DestKey = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false),
                    CreatedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    CreatedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    LastModified = table.Column<DateTime>(type: "datetime2", nullable: false),
                    LastModifiedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    LastModifiedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Deleted = table.Column<DateTime>(type: "datetime2", nullable: true),
                    DeletedBy = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    DeletedByIP = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: true),
                    IsDelete = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_TableRelation", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_TableRelation_Table_DestTableGUID",
                        column: x => x.DestTableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_TableRelation_Table_SrcTableGUID",
                        column: x => x.SrcTableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReportTable",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ChildColumnName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ParentColumnName = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ChildTableAlias = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    ParentTableAlias = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Level = table.Column<int>(type: "int", nullable: false),
                    TableRelationGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ChildTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ParentTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    PathIdentifier = table.Column<int>(type: "int", nullable: true),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportTable", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_ReportTable_Report_ReportGUID",
                        column: x => x.ReportGUID,
                        principalTable: "Report",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportTable_TableRelation_TableRelationGUID",
                        column: x => x.TableRelationGUID,
                        principalTable: "TableRelation",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportTable_Table_ChildTableGUID",
                        column: x => x.ChildTableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportTable_Table_ParentTableGUID",
                        column: x => x.ParentTableGUID,
                        principalTable: "Table",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Field_DeletedBy",
                table: "Field",
                column: "DeletedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Field_TableGUID",
                table: "Field",
                column: "TableGUID");

            migrationBuilder.CreateIndex(
                name: "IX_Report_TargetTableGUID",
                table: "Report",
                column: "TargetTableGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportTable_ChildTableGUID",
                table: "ReportTable",
                column: "ChildTableGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportTable_ParentTableGUID",
                table: "ReportTable",
                column: "ParentTableGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportTable_ReportGUID",
                table: "ReportTable",
                column: "ReportGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportTable_TableRelationGUID",
                table: "ReportTable",
                column: "TableRelationGUID");

            migrationBuilder.CreateIndex(
                name: "IX_SqlDatabase_DeletedBy",
                table: "SqlDatabase",
                column: "DeletedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Table_DeletedBy",
                table: "Table",
                column: "DeletedBy");

            migrationBuilder.CreateIndex(
                name: "IX_Table_SqlDatabaseGUID",
                table: "Table",
                column: "SqlDatabaseGUID");

            migrationBuilder.CreateIndex(
                name: "IX_TableRelation_DeletedBy",
                table: "TableRelation",
                column: "DeletedBy");

            migrationBuilder.CreateIndex(
                name: "IX_TableRelation_DestTableGUID",
                table: "TableRelation",
                column: "DestTableGUID");

            migrationBuilder.CreateIndex(
                name: "IX_TableRelation_SrcTableGUID",
                table: "TableRelation",
                column: "SrcTableGUID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Field");

            migrationBuilder.DropTable(
                name: "ReportTable");

            migrationBuilder.DropTable(
                name: "Report");

            migrationBuilder.DropTable(
                name: "TableRelation");

            migrationBuilder.DropTable(
                name: "Table");

            migrationBuilder.DropTable(
                name: "SqlDatabase");
        }
    }
}
