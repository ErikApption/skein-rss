using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <inheritdoc />
public partial class _20261227221334_ItemTags : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<int>(
            name: "TagAttempts",
            table: "FeedItems",
            type: "INTEGER",
            nullable: false,
            defaultValue: 0);

        migrationBuilder.AddColumn<DateTime>(
            name: "TaggedUtc",
            table: "FeedItems",
            type: "TEXT",
            nullable: true);

        migrationBuilder.CreateTable(
            name: "ItemTags",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                FeedItemId = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                Name = table.Column<string>(type: "TEXT", maxLength: 100, nullable: false),
                Score = table.Column<double>(type: "REAL", nullable: true)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ItemTags", x => x.Id);
                table.ForeignKey(
                    name: "FK_ItemTags_FeedItems_FeedItemId",
                    column: x => x.FeedItemId,
                    principalTable: "FeedItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_FeedItems_TaggedUtc_PublishedUtc",
            table: "FeedItems",
            columns: new[] { "TaggedUtc", "PublishedUtc" });

        migrationBuilder.CreateIndex(
            name: "IX_ItemTags_FeedItemId",
            table: "ItemTags",
            column: "FeedItemId");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ItemTags");

        migrationBuilder.DropIndex(
            name: "IX_FeedItems_TaggedUtc_PublishedUtc",
            table: "FeedItems");

        migrationBuilder.DropColumn(
            name: "TagAttempts",
            table: "FeedItems");

        migrationBuilder.DropColumn(
            name: "TaggedUtc",
            table: "FeedItems");
    }
}
