using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace SkeinRss.Data.Migrations;

/// <summary>
/// Puts every item back in the tagging queue. Tags made before this version came from a topic model whose 8 bit export
/// scored almost every topic about the same, and from a place model that read the text without its start token.
/// The stage 1 class (<c>FeedItems.Tag</c>) was right and is kept.
/// </summary>
public partial class _20261227222907_RetagItems : Migration
{
    /// <inheritdoc />
    protected override void Up(MigrationBuilder migrationBuilder)
    {
        migrationBuilder.Sql("DELETE FROM \"ItemTags\";");
        migrationBuilder.Sql("UPDATE \"FeedItems\" SET \"TaggedUtc\" = NULL, \"TagAttempts\" = 0;");
    }

    /// <inheritdoc />
    protected override void Down(MigrationBuilder migrationBuilder)
    {
        // Nothing to undo: the worker tags the items again.
    }
}
