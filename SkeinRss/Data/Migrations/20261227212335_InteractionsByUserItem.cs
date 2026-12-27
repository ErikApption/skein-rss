using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <inheritdoc />
public partial class _20261227212335_InteractionsByUserItem : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.CreateIndex(
            name: "IX_ArticleInteractions_UserId_FeedItemId",
            table: "ArticleInteractions",
            columns: new[] { "UserId", "FeedItemId" });
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropIndex(
            name: "IX_ArticleInteractions_UserId_FeedItemId",
            table: "ArticleInteractions");
    }
}
