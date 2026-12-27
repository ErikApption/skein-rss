using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore;

namespace SkeinRss.Data;

public class AppDbContext(DbContextOptions<AppDbContext> options) : IdentityDbContext<AppUser>(options)
{
    public DbSet<Feed> Feeds => Set<Feed>();
    public DbSet<FeedItem> FeedItems => Set<FeedItem>();
    public DbSet<Category> Categories => Set<Category>();
    public DbSet<Subscription> Subscriptions => Set<Subscription>();
    public DbSet<ArticleInteraction> ArticleInteractions => Set<ArticleInteraction>();

    protected override void OnModelCreating(ModelBuilder builder)
    {
        base.OnModelCreating(builder);

        builder.Entity<Feed>(e =>
        {
            e.HasIndex(x => x.Url).IsUnique();
            e.Property(x => x.Url).IsRequired();
        });

        builder.Entity<FeedItem>(e =>
        {
            e.HasIndex(x => new { x.FeedId, x.Guid }).IsUnique();
            e.HasIndex(x => new { x.FeedId, x.PublishedUtc });
            e.HasOne(x => x.Feed).WithMany(x => x.Items).HasForeignKey(x => x.FeedId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Category>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Name }).IsUnique();
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<ArticleInteraction>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.Kind, x.OccurredUtc });
            e.HasIndex(x => new { x.UserId, x.FeedItemId });
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.FeedItem).WithMany().HasForeignKey(x => x.FeedItemId).OnDelete(DeleteBehavior.Cascade);
        });

        builder.Entity<Subscription>(e =>
        {
            e.HasIndex(x => new { x.UserId, x.FeedId }).IsUnique();
            e.HasOne<AppUser>().WithMany().HasForeignKey(x => x.UserId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Feed).WithMany().HasForeignKey(x => x.FeedId).OnDelete(DeleteBehavior.Cascade);
            e.HasOne(x => x.Category).WithMany().HasForeignKey(x => x.CategoryId).OnDelete(DeleteBehavior.Restrict);
        });
    }
}
