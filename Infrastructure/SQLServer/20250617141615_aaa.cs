using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.SQLServer
{
    /// <inheritdoc />
    public partial class aaa : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "IsGroup",
                table: "ConditionGroup",
                type: "bit",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<Guid>(
                name: "OperatorGUID",
                table: "ConditionGroup",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<Guid>(
                name: "TargetFieldGUID",
                table: "ConditionGroup",
                type: "uniqueidentifier",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "TargetValue",
                table: "ConditionGroup",
                type: "nvarchar(max)",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "Operator",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(256)", maxLength: 256, nullable: false),
                    Gkey = table.Column<int>(type: "int", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Operator", x => x.GUID);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_OperatorGUID",
                table: "ConditionGroup",
                column: "OperatorGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_TargetFieldGUID",
                table: "ConditionGroup",
                column: "TargetFieldGUID");

            migrationBuilder.AddForeignKey(
                name: "FK_ConditionGroup_Operator_OperatorGUID",
                table: "ConditionGroup",
                column: "OperatorGUID",
                principalTable: "Operator",
                principalColumn: "GUID",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ConditionGroup_ReportField_TargetFieldGUID",
                table: "ConditionGroup",
                column: "TargetFieldGUID",
                principalTable: "ReportField",
                principalColumn: "GUID",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_ConditionGroup_Report_ReportGUID",
                table: "ConditionGroup",
                column: "ReportGUID",
                principalTable: "Report",
                principalColumn: "GUID",
                onDelete: ReferentialAction.Restrict);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_ConditionGroup_Operator_OperatorGUID",
                table: "ConditionGroup");

            migrationBuilder.DropForeignKey(
                name: "FK_ConditionGroup_ReportField_TargetFieldGUID",
                table: "ConditionGroup");

            migrationBuilder.DropForeignKey(
                name: "FK_ConditionGroup_Report_ReportGUID",
                table: "ConditionGroup");

            migrationBuilder.DropTable(
                name: "Operator");

            migrationBuilder.DropIndex(
                name: "IX_ConditionGroup_OperatorGUID",
                table: "ConditionGroup");

            migrationBuilder.DropIndex(
                name: "IX_ConditionGroup_TargetFieldGUID",
                table: "ConditionGroup");

            migrationBuilder.DropColumn(
                name: "IsGroup",
                table: "ConditionGroup");

            migrationBuilder.DropColumn(
                name: "OperatorGUID",
                table: "ConditionGroup");

            migrationBuilder.DropColumn(
                name: "TargetFieldGUID",
                table: "ConditionGroup");

            migrationBuilder.DropColumn(
                name: "TargetValue",
                table: "ConditionGroup");
        }
    }
}
