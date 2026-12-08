using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace Alusekis.Api.Data.Migrations
{
    /// <inheritdoc />
    public partial class AddCatalogMerge : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.CreateTable(
                name: "CatalogMerges",
                columns: table => new
                {
                    Id = table.Column<long>(type: "INTEGER", nullable: false)
                        .Annotation("Sqlite:Autoincrement", true),
                    EntityType = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                    SourceId = table.Column<long>(type: "INTEGER", nullable: false),
                    TargetId = table.Column<long>(type: "INTEGER", nullable: false),
                    MovedPrices = table.Column<int>(type: "INTEGER", nullable: false),
                    MergedAt = table.Column<DateTime>(type: "TEXT", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CatalogMerges", x => x.Id);
                    table.CheckConstraint("CK_CatalogMerges_Different", "\"SourceId\" <> \"TargetId\"");
                });

            migrationBuilder.CreateIndex(
                name: "IX_CatalogMerges_EntityType_SourceId",
                table: "CatalogMerges",
                columns: new[] { "EntityType", "SourceId" },
                unique: true);

            // Price entries stay immutable, with one exception: their product or store may change
            // to the target of a recorded merge. (A later migration that rebuilds PriceEntries or
            // CatalogMerges must recreate these triggers.)
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "TR_PriceEntries_NoUpdate";""");
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_PriceEntries_NoUpdate"
                BEFORE UPDATE OF "PriceCents", "ObservedAt", "CreatedAt", "IsLargeChange", "Id"
                ON "PriceEntries"
                BEGIN
                    SELECT RAISE(ABORT, 'PriceEntries are immutable; insert a new row instead');
                END;
                """);
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_PriceEntries_MoveOnlyByMerge"
                BEFORE UPDATE OF "ProductId", "StoreId" ON "PriceEntries"
                WHEN (NEW."ProductId" <> OLD."ProductId" AND NOT EXISTS (
                        SELECT 1 FROM "CatalogMerges" WHERE "EntityType" = 'Product'
                            AND "SourceId" = OLD."ProductId" AND "TargetId" = NEW."ProductId"))
                    OR (NEW."StoreId" <> OLD."StoreId" AND NOT EXISTS (
                        SELECT 1 FROM "CatalogMerges" WHERE "EntityType" = 'Store'
                            AND "SourceId" = OLD."StoreId" AND "TargetId" = NEW."StoreId"))
                BEGIN
                    SELECT RAISE(ABORT, 'PriceEntries are immutable; they move only when duplicates are merged');
                END;
                """);
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "TR_PriceEntries_MoveOnlyByMerge";""");
            migrationBuilder.Sql("""DROP TRIGGER IF EXISTS "TR_PriceEntries_NoUpdate";""");
            migrationBuilder.Sql("""
                CREATE TRIGGER "TR_PriceEntries_NoUpdate"
                BEFORE UPDATE OF "ProductId", "StoreId", "PriceCents", "ObservedAt", "CreatedAt", "IsLargeChange", "Id"
                ON "PriceEntries"
                BEGIN
                    SELECT RAISE(ABORT, 'PriceEntries are immutable; insert a new row instead');
                END;
                """);

            migrationBuilder.DropTable(
                name: "CatalogMerges");
        }
    }
}
