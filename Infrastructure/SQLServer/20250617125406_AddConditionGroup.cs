using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Infrastructure.SQLServer
{
    /// <inheritdoc />
    public partial class AddConditionGroup : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "ConditionGroup",
                columns: table => new
                {
                    GUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    ReportGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    PConditionGroupGUID = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    ConditionCombinationType = table.Column<int>(type: "int", nullable: false),
                    Path = table.Column<string>(type: "nvarchar(128)", maxLength: 128, nullable: false),
                    Level = table.Column<int>(type: "int", nullable: false),
                    Gkey = table.Column<int>(type: "int", nullable: false),
                    Created = table.Column<DateTime>(type: "datetime2", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ConditionGroup", x => x.GUID);
                    table.ForeignKey(
                        name: "FK_ConditionGroup_ConditionGroup_PConditionGroupGUID",
                        column: x => x.PConditionGroupGUID,
                        principalTable: "ConditionGroup",
                        principalColumn: "GUID",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_Gkey",
                table: "ConditionGroup",
                column: "Gkey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_Level",
                table: "ConditionGroup",
                column: "Level");

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_Path",
                table: "ConditionGroup",
                column: "Path",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_PConditionGroupGUID",
                table: "ConditionGroup",
                column: "PConditionGroupGUID");

            migrationBuilder.CreateIndex(
                name: "IX_ConditionGroup_ReportGUID",
                table: "ConditionGroup",
                column: "ReportGUID");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "ConditionGroup");
        }
    }
}
