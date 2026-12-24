using Ticket.Shared.Entities;
using Microsoft.EntityFrameworkCore;

namespace Ticket.Shared.Data;

public class TicketingDbContext(DbContextOptions<TicketingDbContext> options) : DbContext(options)
{
    public DbSet<Event> Events => Set<Event>();
    public DbSet<User> Users => Set<User>();
    public DbSet<Booking> Bookings => Set<Booking>();
    public DbSet<OutboxMessage> OutboxMessages => Set<OutboxMessage>();
    public DbSet<ProcessedMessage> ProcessedMessages => Set<ProcessedMessage>();

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        modelBuilder.Entity<Event>(entity =>
        {
            entity.ToTable("Events");
            entity.HasKey(e => e.Id);
            entity.Property(e => e.Title).IsRequired();
            entity.Property(e => e.Venue).IsRequired();
            entity.Property(e => e.Price).HasPrecision(18, 2);

            if (Database.IsSqlServer())
            {
                entity.Property(e => e.RowVersion).IsRowVersion();
            }
            else
            {
                entity.Ignore(e => e.RowVersion);
            }
        });

        modelBuilder.Entity<User>(entity =>
        {
            entity.ToTable("Users");
            entity.HasKey(u => u.Id);
            entity.HasIndex(u => u.Email).IsUnique();
            entity.Property(u => u.FullName).IsRequired();
        });

        modelBuilder.Entity<Booking>(entity =>
        {
            entity.ToTable("Bookings");
            entity.HasKey(b => b.Id);
            entity.Property(b => b.Status)
                .HasConversion<string>()
                .HasMaxLength(20);
            entity.HasIndex(b => b.UserId);
            entity.HasIndex(b => b.Status);
            entity.HasIndex(b => b.CorrelationId);
            entity.HasIndex(b => new { b.UserId, b.EventId })
                .IsUnique()
                .HasFilter("[Status] = 'Pending'");

            entity.HasOne(b => b.Event)
                .WithMany(e => e.Bookings)
                .HasForeignKey(b => b.EventId)
                .OnDelete(DeleteBehavior.Restrict);

            entity.HasOne(b => b.User)
                .WithMany(u => u.Bookings)
                .HasForeignKey(b => b.UserId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<OutboxMessage>(entity =>
        {
            entity.ToTable("OutboxMessages");
            entity.HasKey(o => o.Id);
            entity.HasIndex(o => o.PublishedAt);
        });

        modelBuilder.Entity<ProcessedMessage>(entity =>
        {
            entity.ToTable("ProcessedMessages");
            entity.HasKey(p => p.MessageId);
        });
    }
}
