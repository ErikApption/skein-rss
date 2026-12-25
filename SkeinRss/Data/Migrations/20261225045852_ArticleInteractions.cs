using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <inheritdoc />
public partial class _20261225045852_ArticleInteractions : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateTable(
            name: "ArticleInteractions",
            columns: table => new
            {
                Id = table.Column<long>(type: "INTEGER", nullable: false)
                    .Annotation("Sqlite:Autoincrement", true),
                UserId = table.Column<string>(type: "TEXT", nullable: false),
                FeedItemId = table.Column<long>(type: "INTEGER", nullable: false),
                Kind = table.Column<int>(type: "INTEGER", nullable: false),
                OccurredUtc = table.Column<DateTime>(type: "TEXT", nullable: false)
            },
            constraints: table =>
            {
                table.PrimaryKey("PK_ArticleInteractions", x => x.Id);
                table.ForeignKey(
                    name: "FK_ArticleInteractions_AspNetUsers_UserId",
                    column: x => x.UserId,
                    principalTable: "AspNetUsers",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
                table.ForeignKey(
                    name: "FK_ArticleInteractions_FeedItems_FeedItemId",
                    column: x => x.FeedItemId,
                    principalTable: "FeedItems",
                    principalColumn: "Id",
                    onDelete: ReferentialAction.Cascade);
            });

        migrationBuilder.CreateIndex(
            name: "IX_ArticleInteractions_FeedItemId",
            table: "ArticleInteractions",
            column: "FeedItemId");

        migrationBuilder.CreateIndex(
            name: "IX_ArticleInteractions_UserId_Kind_OccurredUtc",
            table: "ArticleInteractions",
            columns: new[] { "UserId", "Kind", "OccurredUtc" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropTable(
            name: "ArticleInteractions");
    }
}
