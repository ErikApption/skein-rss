using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <inheritdoc />
public partial class _20261227214445_FeedItemTag : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "Tag",
            table: "FeedItems",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "Tag",
            table: "FeedItems");
    }
}
