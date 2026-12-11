using System;
using Microsoft.EntityFrameworkCore.Migrations;
using Npgsql.EntityFrameworkCore.PostgreSQL.Metadata;

#nullable disable

namespace BillsMinimalApi.Migrations
{
    /// <inheritdoc />
    public partial class AddSpaces : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            // 1. Add DisplayName nullable, backfill from email local part, then make NOT NULL.
            migrationBuilder.AddColumn<string>(
                name: "DisplayName",
                table: "AspNetUsers",
                type: "character varying(60)",
                maxLength: 60,
                nullable: true);

            migrationBuilder.Sql("""
                UPDATE "AspNetUsers"
                SET "DisplayName" = COALESCE(NULLIF(BTRIM(LEFT(split_part(COALESCE("Email", ''), '@', 1), 60)), ''), 'User');
                """);

            migrationBuilder.AlterColumn<string>(
                name: "DisplayName",
                table: "AspNetUsers",
                type: "character varying(60)",
                maxLength: 60,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(60)",
                oldMaxLength: 60,
                oldNullable: true);

            // 2. Create Spaces, SpaceMembers, SpaceInvites and their indexes.
            migrationBuilder.CreateTable(
                name: "Spaces",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    Name = table.Column<string>(type: "character varying(60)", maxLength: 60, nullable: false),
                    IsPersonal = table.Column<bool>(type: "boolean", nullable: false),
                    PersonalOwnerId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    Version = table.Column<int>(type: "integer", nullable: false),
                    CreateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UpdateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Spaces", x => x.Id);
                    table.ForeignKey(
                        name: "FK_Spaces_AspNetUsers_PersonalOwnerId",
                        column: x => x.PersonalOwnerId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SpaceInvites",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false)
                        .Annotation("Npgsql:ValueGenerationStrategy", NpgsqlValueGenerationStrategy.IdentityByDefaultColumn),
                    SpaceId = table.Column<long>(type: "bigint", nullable: false),
                    TokenHash = table.Column<string>(type: "character(64)", fixedLength: true, maxLength: 64, nullable: false),
                    CreatedByUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    CreateTime = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    ExpiresAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false),
                    UsedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true),
                    UsedByUserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: true),
                    CancelledAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpaceInvites", x => x.Id);
                    table.ForeignKey(
                        name: "FK_SpaceInvites_AspNetUsers_CreatedByUserId",
                        column: x => x.CreatedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SpaceInvites_AspNetUsers_UsedByUserId",
                        column: x => x.UsedByUserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.SetNull);
                    table.ForeignKey(
                        name: "FK_SpaceInvites_Spaces_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "Spaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateTable(
                name: "SpaceMembers",
                columns: table => new
                {
                    SpaceId = table.Column<long>(type: "bigint", nullable: false),
                    UserId = table.Column<string>(type: "character varying(450)", maxLength: 450, nullable: false),
                    JoinedAt = table.Column<DateTime>(type: "timestamp with time zone", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_SpaceMembers", x => new { x.SpaceId, x.UserId });
                    table.ForeignKey(
                        name: "FK_SpaceMembers_AspNetUsers_UserId",
                        column: x => x.UserId,
                        principalTable: "AspNetUsers",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                    table.ForeignKey(
                        name: "FK_SpaceMembers_Spaces_SpaceId",
                        column: x => x.SpaceId,
                        principalTable: "Spaces",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Cascade);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Spaces_PersonalOwnerId",
                table: "Spaces",
                column: "PersonalOwnerId",
                unique: true,
                filter: "\"PersonalOwnerId\" IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_SpaceMembers_UserId",
                table: "SpaceMembers",
                column: "UserId");

            migrationBuilder.CreateIndex(
                name: "IX_SpaceInvites_CreatedByUserId",
                table: "SpaceInvites",
                column: "CreatedByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_SpaceInvites_SpaceId",
                table: "SpaceInvites",
                column: "SpaceId");

            migrationBuilder.CreateIndex(
                name: "IX_SpaceInvites_TokenHash",
                table: "SpaceInvites",
                column: "TokenHash",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_SpaceInvites_UsedByUserId",
                table: "SpaceInvites",
                column: "UsedByUserId");

            // 3. Create one Personal space + membership for every existing user.
            migrationBuilder.Sql("""
                INSERT INTO "Spaces" ("Name", "IsPersonal", "PersonalOwnerId", "Version", "CreateTime")
                SELECT 'Personal', TRUE, u."Id", 1, now()
                FROM "AspNetUsers" AS u;

                INSERT INTO "SpaceMembers" ("SpaceId", "UserId", "JoinedAt")
                SELECT s."Id", s."PersonalOwnerId", s."CreateTime"
                FROM "Spaces" AS s
                WHERE s."IsPersonal" AND s."PersonalOwnerId" IS NOT NULL;
                """);

            // 4. Add nullable SpaceId and PaidByUserId columns before backfilling.
            migrationBuilder.AddColumn<long>(
                name: "SpaceId",
                table: "Bills",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaidByUserId",
                table: "Bills",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SpaceId",
                table: "BillSeries",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaidByUserId",
                table: "BillSeries",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SpaceId",
                table: "Expenses",
                type: "bigint",
                nullable: true);

            migrationBuilder.AddColumn<string>(
                name: "PaidByUserId",
                table: "Expenses",
                type: "character varying(450)",
                maxLength: 450,
                nullable: true);

            migrationBuilder.AddColumn<long>(
                name: "SpaceId",
                table: "ReceiptPhotos",
                type: "bigint",
                nullable: true);

            // 5. Backfill SpaceId from each owner's Personal space, and PaidByUserId.
            migrationBuilder.Sql("""
                UPDATE "Bills" AS b
                SET "SpaceId" = s."Id",
                    "PaidByUserId" = CASE WHEN b."Paid" THEN b."OwnerId" ELSE NULL END
                FROM "Spaces" AS s
                WHERE s."PersonalOwnerId" = b."OwnerId";

                UPDATE "BillSeries" AS bs
                SET "SpaceId" = s."Id",
                    "PaidByUserId" = CASE WHEN bs."PaysItself" THEN bs."OwnerId" ELSE NULL END
                FROM "Spaces" AS s
                WHERE s."PersonalOwnerId" = bs."OwnerId";

                UPDATE "Expenses" AS e
                SET "SpaceId" = s."Id",
                    "PaidByUserId" = e."OwnerId"
                FROM "Spaces" AS s
                WHERE s."PersonalOwnerId" = e."OwnerId";

                UPDATE "ReceiptPhotos" AS p
                SET "SpaceId" = s."Id"
                FROM "Spaces" AS s
                WHERE s."PersonalOwnerId" = p."OwnerId";
                """);

            // 6. Enforce NOT NULL on SpaceId (all four tables) and Expenses.PaidByUserId.
            migrationBuilder.AlterColumn<long>(
                name: "SpaceId",
                table: "Bills",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "SpaceId",
                table: "BillSeries",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "SpaceId",
                table: "Expenses",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            migrationBuilder.AlterColumn<string>(
                name: "PaidByUserId",
                table: "Expenses",
                type: "character varying(450)",
                maxLength: 450,
                nullable: false,
                oldClrType: typeof(string),
                oldType: "character varying(450)",
                oldMaxLength: 450,
                oldNullable: true);

            migrationBuilder.AlterColumn<long>(
                name: "SpaceId",
                table: "ReceiptPhotos",
                type: "bigint",
                nullable: false,
                oldClrType: typeof(long),
                oldType: "bigint",
                oldNullable: true);

            // 7. Add replacement SpaceId/PaidByUserId indexes and foreign keys.
            migrationBuilder.CreateIndex(
                name: "IX_Bills_PaidByUserId",
                table: "Bills",
                column: "PaidByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Bills_SpaceId_Paid_DueDate",
                table: "Bills",
                columns: new[] { "SpaceId", "Paid", "DueDate" });

            migrationBuilder.CreateIndex(
                name: "IX_BillSeries_PaidByUserId",
                table: "BillSeries",
                column: "PaidByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_BillSeries_SpaceId_Stopped",
                table: "BillSeries",
                columns: new[] { "SpaceId", "Stopped" });

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_PaidByUserId",
                table: "Expenses",
                column: "PaidByUserId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_SpaceId_Date",
                table: "Expenses",
                columns: new[] { "SpaceId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptPhotos_SpaceId",
                table: "ReceiptPhotos",
                column: "SpaceId");

            migrationBuilder.AddForeignKey(
                name: "FK_Bills_AspNetUsers_PaidByUserId",
                table: "Bills",
                column: "PaidByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Bills_Spaces_SpaceId",
                table: "Bills",
                column: "SpaceId",
                principalTable: "Spaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_BillSeries_AspNetUsers_PaidByUserId",
                table: "BillSeries",
                column: "PaidByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_BillSeries_Spaces_SpaceId",
                table: "BillSeries",
                column: "SpaceId",
                principalTable: "Spaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_AspNetUsers_PaidByUserId",
                table: "Expenses",
                column: "PaidByUserId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Restrict);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_Spaces_SpaceId",
                table: "Expenses",
                column: "SpaceId",
                principalTable: "Spaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ReceiptPhotos_Spaces_SpaceId",
                table: "ReceiptPhotos",
                column: "SpaceId",
                principalTable: "Spaces",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            // 8. Drop old OwnerId FKs, indexes, and columns on those four tables.
            // BankAccounts and BankRows stay on OwnerId untouched.
            migrationBuilder.DropForeignKey(
                name: "FK_Bills_AspNetUsers_OwnerId",
                table: "Bills");

            migrationBuilder.DropForeignKey(
                name: "FK_BillSeries_AspNetUsers_OwnerId",
                table: "BillSeries");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_AspNetUsers_OwnerId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_ReceiptPhotos_AspNetUsers_OwnerId",
                table: "ReceiptPhotos");

            migrationBuilder.DropIndex(
                name: "IX_Bills_OwnerId_Paid_DueDate",
                table: "Bills");

            migrationBuilder.DropIndex(
                name: "IX_BillSeries_OwnerId_Stopped",
                table: "BillSeries");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_OwnerId_Date",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_ReceiptPhotos_OwnerId",
                table: "ReceiptPhotos");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "BillSeries");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "OwnerId",
                table: "ReceiptPhotos");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropForeignKey(
                name: "FK_Bills_AspNetUsers_PaidByUserId",
                table: "Bills");

            migrationBuilder.DropForeignKey(
                name: "FK_Bills_Spaces_SpaceId",
                table: "Bills");

            migrationBuilder.DropForeignKey(
                name: "FK_BillSeries_AspNetUsers_PaidByUserId",
                table: "BillSeries");

            migrationBuilder.DropForeignKey(
                name: "FK_BillSeries_Spaces_SpaceId",
                table: "BillSeries");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_AspNetUsers_PaidByUserId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_Expenses_Spaces_SpaceId",
                table: "Expenses");

            migrationBuilder.DropForeignKey(
                name: "FK_ReceiptPhotos_Spaces_SpaceId",
                table: "ReceiptPhotos");

            migrationBuilder.DropTable(
                name: "SpaceInvites");

            migrationBuilder.DropTable(
                name: "SpaceMembers");

            migrationBuilder.DropTable(
                name: "Spaces");

            migrationBuilder.DropIndex(
                name: "IX_ReceiptPhotos_SpaceId",
                table: "ReceiptPhotos");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_PaidByUserId",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_Expenses_SpaceId_Date",
                table: "Expenses");

            migrationBuilder.DropIndex(
                name: "IX_BillSeries_PaidByUserId",
                table: "BillSeries");

            migrationBuilder.DropIndex(
                name: "IX_BillSeries_SpaceId_Stopped",
                table: "BillSeries");

            migrationBuilder.DropIndex(
                name: "IX_Bills_PaidByUserId",
                table: "Bills");

            migrationBuilder.DropIndex(
                name: "IX_Bills_SpaceId_Paid_DueDate",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                table: "ReceiptPhotos");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                table: "Expenses");

            migrationBuilder.DropColumn(
                name: "PaidByUserId",
                table: "BillSeries");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                table: "BillSeries");

            migrationBuilder.DropColumn(
                name: "PaidByUserId",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "SpaceId",
                table: "Bills");

            migrationBuilder.DropColumn(
                name: "DisplayName",
                table: "AspNetUsers");

            migrationBuilder.RenameColumn(
                name: "PaidByUserId",
                table: "Expenses",
                newName: "OwnerId");

            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "ReceiptPhotos",
                type: "character varying(450)",
                maxLength: 450,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "BillSeries",
                type: "character varying(450)",
                maxLength: 450,
                nullable: false,
                defaultValue: "");

            migrationBuilder.AddColumn<string>(
                name: "OwnerId",
                table: "Bills",
                type: "character varying(450)",
                maxLength: 450,
                nullable: false,
                defaultValue: "");

            migrationBuilder.CreateIndex(
                name: "IX_ReceiptPhotos_OwnerId",
                table: "ReceiptPhotos",
                column: "OwnerId");

            migrationBuilder.CreateIndex(
                name: "IX_Expenses_OwnerId_Date",
                table: "Expenses",
                columns: new[] { "OwnerId", "Date" });

            migrationBuilder.CreateIndex(
                name: "IX_BillSeries_OwnerId_Stopped",
                table: "BillSeries",
                columns: new[] { "OwnerId", "Stopped" });

            migrationBuilder.CreateIndex(
                name: "IX_Bills_OwnerId_Paid_DueDate",
                table: "Bills",
                columns: new[] { "OwnerId", "Paid", "DueDate" });

            migrationBuilder.AddForeignKey(
                name: "FK_Bills_AspNetUsers_OwnerId",
                table: "Bills",
                column: "OwnerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_BillSeries_AspNetUsers_OwnerId",
                table: "BillSeries",
                column: "OwnerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_Expenses_AspNetUsers_OwnerId",
                table: "Expenses",
                column: "OwnerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);

            migrationBuilder.AddForeignKey(
                name: "FK_ReceiptPhotos_AspNetUsers_OwnerId",
                table: "ReceiptPhotos",
                column: "OwnerId",
                principalTable: "AspNetUsers",
                principalColumn: "Id",
                onDelete: ReferentialAction.Cascade);
        }
    }
}
