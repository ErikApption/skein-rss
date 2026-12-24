using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <inheritdoc />
public partial class _20261224155620_FeedAccentColor : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.AddColumn<string>(
            name: "AccentColor",
            table: "Feeds",
            type: "TEXT",
            nullable: true);

        migrationBuilder.AddColumn<string>(
            name: "AccentIconUrl",
            table: "Feeds",
            type: "TEXT",
            nullable: true);
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.DropColumn(
            name: "AccentColor",
            table: "Feeds");

        migrationBuilder.DropColumn(
            name: "AccentIconUrl",
            table: "Feeds");
    }
}
