using Microsoft.EntityFrameworkCore;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// Phase 0 model: only what the technical trials need. The full schema and its migrations belong to block 1a.
/// </summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    private const string CaseInsensitive = "Latin1_General_100_CI_AS";

    public DbSet<Instrument> Instruments => Set<Instrument>();
    public DbSet<Calibration> Calibrations => Set<Calibration>();
    public DbSet<InstrumentType> InstrumentTypes => Set<InstrumentType>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Location> Locations => Set<Location>();

    public static DbContextOptions<InventoryDbContext> OptionsFor(string connectionString) =>
        new DbContextOptionsBuilder<InventoryDbContext>()
            .UseSqlServer(connectionString, sql => sql.UseCompatibilityLevel(150))
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("app");

        modelBuilder.Entity<InstrumentType>(e =>
        {
            e.ToTable("InstrumentType");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.Name).IsUnique();
        });
        modelBuilder.Entity<Department>(e =>
        {
            e.ToTable("Department");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.Name).IsUnique();
        });
        modelBuilder.Entity<Location>(e =>
        {
            e.ToTable("Location");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Name).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.Name).IsUnique();
        });

        modelBuilder.Entity<Instrument>(e =>
        {
            e.ToTable("Instrument", t => t.HasCheckConstraint(
                "CK_Instrument_Interval",
                "([SubjectToCalibration] = 0 OR [IntervalMonths] IS NOT NULL) AND ([IntervalMonths] IS NULL OR [IntervalMonths] BETWEEN 1 AND 120)"));
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.Code).HasMaxLength(50).UseCollation(CaseInsensitive);
            e.Property(x => x.Description).HasMaxLength(200).UseCollation(CaseInsensitive);
            e.Property(x => x.Serial).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.Code).IsUnique();
            e.HasOne<InstrumentType>().WithMany().HasForeignKey(x => x.TypeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<Calibration>(e =>
        {
            e.ToTable("Calibration");
            e.Property(x => x.Id).ValueGeneratedNever();
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasIndex(x => new { x.InstrumentId, x.Date, x.Id })
                .IsDescending(false, true, true)
                .IncludeProperties(x => new { x.Suitable, x.InTolerance });
        });

        modelBuilder.Entity<CalibrationVoid>(e =>
        {
            e.ToTable("CalibrationVoid");
            e.HasKey(x => x.CalibrationId);
            e.Property(x => x.Reason).HasMaxLength(500);
            e.HasOne<Calibration>().WithOne(x => x.Void).HasForeignKey<CalibrationVoid>(x => x.CalibrationId)
                .OnDelete(DeleteBehavior.Restrict);
        });

        modelBuilder.Entity<CalibrationDocument>(e =>
        {
            e.ToTable("CalibrationDocument");
            e.HasKey(x => x.CalibrationId);
            e.Property(x => x.CalibrationId).ValueGeneratedNever();
            e.Property(x => x.FileName).HasMaxLength(260);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Sha256).HasColumnType("binary(32)");
            // Declared only to create the column. IDocumentStore is the only code that reads or writes it.
            e.Property<byte[]>("Content").HasColumnType("varbinary(max)");
            e.HasOne<Calibration>().WithOne().HasForeignKey<CalibrationDocument>(x => x.CalibrationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }
}
