using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BillsMinimalApi.Migrations
{
    /// <inheritdoc />
    public partial class AddRepeatingBills : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<bool>(
                name: "ChargedToCard",
                table: "Bills",
                type: "boolean",
                nullable: false,
                defaultValue: false);

            migrationBuilder.AddColumn<long>(
                name: "SeriesId",
                table: "Bills",
                type: "bigint",
                nullable: true);

            migrationBuilder.CreateTable(
                name: "BillSeries",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    OwnerId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    Unit = table.Column<string>(type: "character varying(8)", maxLength: 8, nullable: false),
                    Every = table.Column<int>(type: "integer", nullable: false),
                    AnchorDay = table.Column<int>(type: "integer", nullable: false),
                    LastDueDate = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    PaysItself = table.Column<bool>(type: "boolean", nullable: false),
                    AutoPaidThrough = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Stopped = table.Column<bool>(type: "boolean", nullable: false),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_BillSeries", x => x.Id);
                    table.CheckConstraint("CK_BillSeries_AnchorDay", "\"AnchorDay\" BETWEEN 1 AND 31");
                    table.CheckConstraint("CK_BillSeries_Every", "(\"Unit\" = 'Week' AND \"Every\" BETWEEN 1 AND 4) OR (\"Unit\" = 'Month' AND \"Every\" BETWEEN 1 AND 12)");
                    table.ForeignKey(
                        name: "FK_BillSeries_AspNetUsers_OwnerId",
                        column: x => x.OwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Bills_SeriesId_DueDate",
                table: "Bills",
                columns: new[] { "SeriesId", "DueDate" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_BillSeries_OwnerId_Stopped",
                table: "BillSeries",
                columns: new[] { "OwnerId", "Stopped" });

            migrationBuilder.AddForeignKey(
                name: "FK_Bills_BillSeries_SeriesId",
                table: "Bills",
                column: "SeriesId",
                principalTable: "BillSeries",
                principalColumn: "Id",
                onDelete: ReferentialAction.SetNull);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Bills_BillSeries_SeriesId",
                table: "Bills");

            migrationBuilder.DropTable(
                name: "BillSeries");

            migrationBuilder.DropIndex(
                name: "IX_Bills_SeriesId_DueDate",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "ChargedToCard",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "SeriesId",
                table: "Bills");
        }
    }
}
