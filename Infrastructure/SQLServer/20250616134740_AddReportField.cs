using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.SQLServer
{
    /// <inheritdoc />
    public partial class AddReportField : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ReportField",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportTableGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    FieldGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Gorder = table.Column<int>(type: "int", nullable: false),
                    IsActive = table.Column<bool>(type: "bit", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReportField", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_ReportField_Field_FieldGUID",
                        column: x => x.FieldGUID,
                        principalTable: "Field",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportField_ReportTable_ReportTableGUID",
                        column: x => x.ReportTableGUID,
                        principalTable: "ReportTable",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_ReportField_Report_ReportGUID",
                        column: x => x.ReportGUID,
                        principalTable: "Report",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReportField_FieldGUID",
                table: "ReportField",
                column: "FieldGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportField_ReportGUID",
                table: "ReportField",
                column: "ReportGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ReportField_ReportTableGUID",
                table: "ReportField",
                column: "ReportTableGUID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ReportField");
        }
    }
}
