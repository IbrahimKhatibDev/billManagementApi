using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BillsMinimalApi.Migrations
{
    /// <inheritdoc />
    public partial class MoveReceiptPhotosToObjectStorage : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("DELETE FROM \"ReceiptPhotos\";");

            migrationBuilder.DropColumn(
                name: "Bytes",
                table: "ReceiptPhotos");

            migrationBuilder.AddColumn<long>(
                name: "SizeBytes",
                table: "ReceiptPhotos",
                type: "bigint",
                nullable: false,
                defaultValue: 0L);

            migrationBuilder.AddColumn<string>(
                name: "StorageKey",
                table: "ReceiptPhotos",
                type: "character varying(200)",
                maxLength: 200,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateTable(
                name: "PendingPhotoDeletions",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    StorageKey = table.Column<string>(type: "character varying(200)", maxLength: 200, nullable: false),
                    EnqueuedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    NextAttemptAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    Attempts = table.Column<int>(type: "integer", nullable: false, defaultValue: 0)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_PendingPhotoDeletions", x => x.Id);
                });

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptPhotos_StorageKey",
                table: "ReceiptPhotos",
                column: "StorageKey",
                unique: true);

            migrationBuilder.AddCheckConstraint(
                name: "CK_ReceiptPhotos_SizeBytes",
                table: "ReceiptPhotos",
                sql: "\"SizeBytes\" > 0");

            migrationBuilder.CreateIndex(
                name: "IX_PendingPhotoDeletions_NextAttemptAt",
                table: "PendingPhotoDeletions",
                columns: new[] { "NextAttemptAt", "Id" });

            migrationBuilder.Sql("""
                CREATE OR REPLACE FUNCTION enqueue_receipt_photo_deletion()
                RETURNS TRIGGER AS $$
                BEGIN
                    INSERT INTO "PendingPhotoDeletions" ("StorageKey", "EnqueuedAt", "NextAttemptAt", "Attempts")
                    VALUES (OLD."StorageKey", NOW() AT TIME ZONE 'UTC', NOW() AT TIME ZONE 'UTC', 0);
                    RETURN OLD;
                END;
                $$ LANGUAGE plpgsql;

                CREATE TRIGGER trg_receipt_photos_enqueue_deletion
                AFTER DELETE ON "ReceiptPhotos"
                FOR EACH ROW
                EXECUTE FUNCTION enqueue_receipt_photo_deletion();
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""
                DROP TRIGGER IF EXISTS trg_receipt_photos_enqueue_deletion ON "ReceiptPhotos";
                DROP FUNCTION IF EXISTS enqueue_receipt_photo_deletion();
                """);

            migrationBuilder.DropTable(
                name: "PendingPhotoDeletions");

            migrationBuilder.DropIndex(
                name: "IX_ReceiptPhotos_StorageKey",
                table: "ReceiptPhotos");

            migrationBuilder.DropCheckConstraint(
                name: "CK_ReceiptPhotos_SizeBytes",
                table: "ReceiptPhotos");

            migrationBuilder.DropColumn(
                name: "SizeBytes",
                table: "ReceiptPhotos");

            migrationBuilder.DropColumn(
                name: "StorageKey",
                table: "ReceiptPhotos");

            migrationBuilder.AddColumn<byte[]>(
                name: "Bytes",
                table: "ReceiptPhotos",
                type: "bytea",
                nullable: false,
                defaultValue: new byte[0]);
        }
    }
}
