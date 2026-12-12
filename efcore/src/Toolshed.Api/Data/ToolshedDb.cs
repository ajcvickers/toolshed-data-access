using System.Text;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;
using Toolshed.Api.Domain;
using Toolshed.Api.Infrastructure;

namespace Toolshed.Api.Data;

public sealed class ToolshedDb(DbContextOptions<ToolshedDb> options) : DbContext(options)
{
    /// <summary>Ordinal (code point) collation; the database default (en_US.utf8) must never decide an order (GEN-10).</summary>
    public const string Ordinal = "C";

    public DbSet<Member> Members => Set<Member>();
    public DbSet<Tool> Tools => Set<Tool>();
    public DbSet<Reservation> Reservations => Set<Reservation>();
    public DbSet<Loan> Loans => Set<Loan>();
    public DbSet<LedgerEntry> LedgerEntries => Set<LedgerEntry>();
    public DbSet<IdempotencyRecord> IdempotencyRecords => Set<IdempotencyRecord>();
    public DbSet<ClockState> ClockState => Set<ClockState>();
    public DbSet<ServerSecret> ServerSecrets => Set<ServerSecret>();

    protected override void ConfigureConventions(ModelConfigurationBuilder configurationBuilder)
    {
        // Enums are stored as their spec strings.
        configurationBuilder.Properties<Role>().HaveConversion<WireEnumConverter<Role>>();
        configurationBuilder.Properties<MemberStatus>().HaveConversion<WireEnumConverter<MemberStatus>>();
        configurationBuilder.Properties<ToolCategory>().HaveConversion<WireEnumConverter<ToolCategory>>();
        configurationBuilder.Properties<ToolCondition>().HaveConversion<WireEnumConverter<ToolCondition>>();
        configurationBuilder.Properties<ReservationStatus>().HaveConversion<WireEnumConverter<ReservationStatus>>();
        configurationBuilder.Properties<LoanStatus>().HaveConversion<WireEnumConverter<LoanStatus>>();
        configurationBuilder.Properties<DepositStatus>().HaveConversion<WireEnumConverter<DepositStatus>>();
        configurationBuilder.Properties<LedgerType>().HaveConversion<WireEnumConverter<LedgerType>>();
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Member>(e =>
        {
            e.ToTable("members");
            e.HasIndex(m => m.EmailLower).IsUnique().HasDatabaseName("ix_members_email_lower");
            e.HasIndex(m => m.ApiKeyHash).IsUnique();
            e.HasIndex(m => new { m.CreatedAt, m.Id });
        });

        modelBuilder.Entity<Tool>(e =>
        {
            e.ToTable("tools");
            // TOOL-2: asset tags are unique among tools that are not retired, also under concurrent requests.
            e.HasIndex(t => t.AssetTag).IsUnique().HasFilter("NOT retired").HasDatabaseName("ux_tools_asset_tag_active");
            e.HasIndex(t => new { t.NameLower, t.Id });
        });

        modelBuilder.Entity<Reservation>(e =>
        {
            e.ToTable("reservations");
            e.HasOne<Tool>().WithMany().HasForeignKey(r => r.ToolId);
            e.HasOne<Member>().WithMany().HasForeignKey(r => r.MemberId);
            e.HasIndex(r => new { r.ToolId, r.Status });
            e.HasIndex(r => new { r.MemberId, r.Status });
            e.HasIndex(r => r.StartDate).HasFilter("status = 'reserved'").HasDatabaseName("ix_reservations_reserved_start");
        });

        modelBuilder.Entity<Loan>(e =>
        {
            e.ToTable("loans");
            e.HasOne<Tool>().WithMany().HasForeignKey(l => l.ToolId);
            e.HasOne<Member>().WithMany().HasForeignKey(l => l.MemberId);
            e.HasOne<Reservation>().WithMany().HasForeignKey(l => l.ReservationId);
            e.HasIndex(l => new { l.ToolId, l.Status });
            e.HasIndex(l => new { l.MemberId, l.Status });
        });

        modelBuilder.Entity<LedgerEntry>(e =>
        {
            e.ToTable("ledger_entries");
            e.HasOne<Member>().WithMany().HasForeignKey(l => l.MemberId);
            e.HasOne<Loan>().WithMany().HasForeignKey(l => l.LoanId);
            e.HasOne<Reservation>().WithMany().HasForeignKey(l => l.ReservationId);
            e.HasOne<Tool>().WithMany().HasForeignKey(l => l.ToolId);
            // LED-5: an entry can be waived only once.
            e.HasOne<LedgerEntry>().WithMany().HasForeignKey(l => l.WaivesEntryId);
            e.HasIndex(l => l.WaivesEntryId).IsUnique().HasDatabaseName("ux_ledger_entries_waives_entry_id");
            e.HasIndex(l => new { l.MemberId, l.PostedAt });
        });

        modelBuilder.Entity<IdempotencyRecord>(e =>
        {
            e.ToTable("idempotency_records");
            e.HasKey(r => new { r.MemberId, r.Key });
        });

        modelBuilder.Entity<ServerSecret>(e =>
        {
            e.ToTable("server_secrets");
            e.HasKey(s => s.Name);
        });

        modelBuilder.Entity<ClockState>(e =>
        {
            e.ToTable("clock_state");
            e.Property(c => c.Id).ValueGeneratedNever();
        });

        ApplyNamingAndCollation(modelBuilder);
    }

    /// <summary>snake_case names everywhere; ordinal collation on ids, foreign keys and lower-cased sort columns.</summary>
    private static void ApplyNamingAndCollation(ModelBuilder model)
    {
        foreach (var entity in model.Model.GetEntityTypes())
        {
            foreach (var property in entity.GetProperties())
            {
                property.SetColumnName(SnakeCase(property.Name));
                if (property.ClrType == typeof(string)
                    && (property.Name.EndsWith("Id", StringComparison.Ordinal) || property.Name.EndsWith("Lower", StringComparison.Ordinal)))
                {
                    property.SetCollation(Ordinal);
                }
            }
            foreach (var key in entity.GetKeys()) key.SetName("pk_" + entity.GetTableName());
            foreach (var foreignKey in entity.GetForeignKeys())
                foreignKey.SetConstraintName($"fk_{entity.GetTableName()}_{SnakeCase(foreignKey.Properties[0].Name)}");
        }
    }

    private static string SnakeCase(string name)
    {
        var builder = new StringBuilder();
        for (var i = 0; i < name.Length; i++)
        {
            if (char.IsUpper(name[i]) && i > 0) builder.Append('_');
            builder.Append(char.ToLowerInvariant(name[i]));
        }
        return builder.ToString();
    }

    private sealed class WireEnumConverter<T>() : ValueConverter<T, string>(
        v => WireEnum.Name(v), s => WireEnum.Parse<T>(s)) where T : struct, Enum;
}
