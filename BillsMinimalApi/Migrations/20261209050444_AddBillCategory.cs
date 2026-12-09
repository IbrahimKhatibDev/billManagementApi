using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace BillsMinimalApi.Migrations
{
    /// <inheritdoc />
    public partial class AddBillCategory : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.AddColumn<string>(
                name: "Category",
                table: "Bills",
                type: "character varying(32)",
                maxLength: 32,
                nullable: false,
                // Every bill that exists before this migration is Other — the
                // generated "" is not a member name and would fail to read back.
                defaultValue: "Other");

            migrationBuilder.AddColumn<bool>(
                name: "IsCardPayment",
                table: "Bills",
                type: "boolean",
                nullable: false,
                defaultValue: false);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropColumn(
                name: "Category",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "IsCardPayment",
                table: "Bills");
        }
    }
}
