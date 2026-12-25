using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.EntityFrameworkCore.Metadata.Builders;
using ToolsInventory.Application;
using ToolsInventory.Application.Administration;
using ToolsInventory.Application.Export;
using ToolsInventory.Domain.Appearance;
using ToolsInventory.Domain.Calibrations;
using ToolsInventory.Domain.Instruments;
using ToolsInventory.Domain.People;
using ToolsInventory.Infrastructure.Appearance;
using ToolsInventory.Infrastructure.Export;

namespace ToolsInventory.Infrastructure.Persistence;

/// <summary>
/// The whole schema. Writes go through
/// <see cref="UnitOfWork"/>: saving outside of it is an error. Bulk and raw SQL writes would bypass guard and audit, so
/// ArchitectureTests forbids them in the product.
/// </summary>
public sealed class InventoryDbContext(DbContextOptions<InventoryDbContext> options) : DbContext(options)
{
    public const string MigrationsTable = "MigrationHistory";
    private const string CaseInsensitive = "Latin1_General_100_CI_AS";
    private const int NameLength = DirectorySearch.NameMaximumLength;
    private const int SidLength = 184;

    public DbSet<Instrument> Instruments => Set<Instrument>();
    public DbSet<Calibration> Calibrations => Set<Calibration>();
    public DbSet<CalibrationVoid> CalibrationVoids => Set<CalibrationVoid>();
    public DbSet<CalibrationDocument> CalibrationDocuments => Set<CalibrationDocument>();
    public DbSet<Person> People => Set<Person>();
    public DbSet<Assignment> Assignments => Set<Assignment>();
    public DbSet<InstrumentConditionChange> ConditionChanges => Set<InstrumentConditionChange>();
    public DbSet<InstrumentType> InstrumentTypes => Set<InstrumentType>();
    public DbSet<Department> Departments => Set<Department>();
    public DbSet<Location> Locations => Set<Location>();
    public DbSet<Installation> Installations => Set<Installation>();
    public DbSet<AuditEntry> AuditEntries => Set<AuditEntry>();
    public DbSet<RoleMapping> RoleMappings => Set<RoleMapping>();
    public DbSet<CalibrationNumber> CalibrationNumbers => Set<CalibrationNumber>();
    public DbSet<JobRun> JobRuns => Set<JobRun>();
    public DbSet<Setting> Settings => Set<Setting>();
    public DbSet<ExportTemplateRow> ExportTemplates => Set<ExportTemplateRow>();
    public DbSet<OutboxMail> OutboxMails => Set<OutboxMail>();
    public DbSet<ReminderSent> RemindersSent => Set<ReminderSent>();
    public DbSet<DataProtectionKey> DataProtectionKeys => Set<DataProtectionKey>();
    public DbSet<AppearanceRow> Appearances => Set<AppearanceRow>();
    public DbSet<AppearanceImage> AppearanceImages => Set<AppearanceImage>();
    public DbSet<UserPreference> UserPreferences => Set<UserPreference>();

    private const int MaximumConnectSeconds = 8;

    /// <summary>Set by <see cref="UnitOfWork"/> while a guarded transaction is open.</summary>
    internal WriteScope? Scope { get; set; }

    /// <param name="connectionString">Connection.</param>
    /// <param name="readsAgain">See <see cref="ReadAgain"/>. For the site: whoever writes without a transaction must not have it.</param>
    public static DbContextOptions<InventoryDbContext> OptionsFor(string connectionString, bool readsAgain = false)
    {
        var builder = new DbContextOptionsBuilder<InventoryDbContext>();
        Configure(builder, connectionString, readsAgain);
        return builder.Options;
    }

    public static void Configure(DbContextOptionsBuilder builder, string connectionString, bool readsAgain = false)
    {
        ArgumentNullException.ThrowIfNull(builder);
        builder
            .UseSqlServer(Patient(connectionString), sql =>
            {
                sql.UseCompatibilityLevel(150).MigrationsHistoryTable(MigrationsTable, "ops");
                if (readsAgain)
                {
                    sql.ExecutionStrategy(d => new ReadAgain(d));
                }
            })
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking);
    }

    /// <summary>
    /// A short interruption is waited for by the driver, for a few seconds. A long one ends as soon as SQL Server is back: by
    /// default the driver would go on repeating the last error, for up to a minute, without even trying.
    /// </summary>
    private static string Patient(string connectionString)
    {
        var settings = new SqlConnectionStringBuilder(connectionString) { ConnectRetryCount = 2, ConnectRetryInterval = 2, PoolBlockingPeriod = PoolBlockingPeriod.NeverBlock };
        settings.ConnectTimeout = Math.Min(settings.ConnectTimeout, MaximumConnectSeconds);
        return settings.ConnectionString;
    }
    public override int SaveChanges(bool acceptAllChangesOnSuccess)
    {
        PrepareToSave();
        return base.SaveChanges(acceptAllChangesOnSuccess);
    }

    public override Task<int> SaveChangesAsync(bool acceptAllChangesOnSuccess, CancellationToken cancellationToken = default)
    {
        PrepareToSave();
        return base.SaveChangesAsync(acceptAllChangesOnSuccess, cancellationToken);
    }

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        ArgumentNullException.ThrowIfNull(modelBuilder);
        modelBuilder.HasDefaultSchema("app");
        ConfigureLookups(modelBuilder);
        ConfigureInstruments(modelBuilder);
        ConfigurePeople(modelBuilder);
        ConfigureCalibrations(modelBuilder);
        ConfigureSystem(modelBuilder);
        ConfigureAppearance(modelBuilder);
        ConfigureMailAndExport(modelBuilder);

        // Identifiers are known before saving, so the audit entry can name the new row in the same transaction.
        // Set on each property: from a model-wide setting EF Core writes a snapshot that never matches the model.
        foreach (var type in modelBuilder.Model.GetEntityTypes().Select(t => t.ClrType).ToList())
        {
            if (modelBuilder.Entity(type).Metadata.FindProperty("Id") is { ClrType: var id, ValueGenerated: ValueGenerated.OnAdd } && id == typeof(int))
            {
                modelBuilder.Entity(type).Property<int>("Id").UseHiLo("Ids", "app");
            }
        }
    }

    private static void ConfigureLookups(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<InstrumentType>(e =>
        {
            e.ToTable("InstrumentType", t => t.HasCheckConstraint(
                "CK_InstrumentType_Interval", "[DefaultIntervalMonths] IS NULL OR [DefaultIntervalMonths] BETWEEN 1 AND 120"));
            UniqueText(e, x => x.Name, Department.NameMaximumLength);
        });
        modelBuilder.Entity<Department>(e =>
        {
            e.ToTable("Department");
            UniqueText(e, x => x.Name, Department.NameMaximumLength);
        });
        modelBuilder.Entity<Location>(e =>
        {
            e.ToTable("Location");
            UniqueText(e, x => x.Name, Department.NameMaximumLength);
        });
    }

    private static void ConfigureInstruments(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Instrument>(e =>
        {
            e.ToTable("Instrument", t => t.HasCheckConstraint(
                "CK_Instrument_Interval",
                "([SubjectToCalibration] = 0 OR [IntervalMonths] IS NOT NULL) AND ([IntervalMonths] IS NULL OR [IntervalMonths] BETWEEN 1 AND 120)"));
            UniqueText(e, x => x.Code, Instrument.CodeMaximumLength);
            e.Property(x => x.Description).HasMaxLength(Instrument.DescriptionMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Manufacturer).HasMaxLength(Instrument.NameMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Model).HasMaxLength(Instrument.NameMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Serial).HasMaxLength(Instrument.NameMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Range).HasMaxLength(Instrument.DescriptionMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Resolution).HasMaxLength(Instrument.NameMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Notes).HasMaxLength(Instrument.NotesMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.ConditionNote).HasMaxLength(Instrument.ConditionNoteMaximumLength).UseCollation(CaseInsensitive);
            // Without a constraint that ties them to the condition: the version before this one does not empty them when the instrument is back.
            e.Property(x => x.LoanTo).HasMaxLength(Loan.BorrowerMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.LegacyId).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.LegacyId).IsUnique();
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasOne<InstrumentType>().WithMany().HasForeignKey(x => x.TypeId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Department>().WithMany().HasForeignKey(x => x.DepartmentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Location>().WithMany().HasForeignKey(x => x.LocationId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<InstrumentConditionChange>(e =>
        {
            e.ToTable("InstrumentConditionChange", t => t.HasCheckConstraint(
                "CK_InstrumentConditionChange_Reason", "LEN(LTRIM([Reason])) > 0"));
            e.Property(x => x.Reason).HasMaxLength(Instrument.ConditionNoteMaximumLength);
            e.Property(x => x.ChangedBy).HasMaxLength(NameLength);
            e.Property(x => x.ChangedAt).HasPrecision(0);
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigurePeople(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Person>(e =>
        {
            e.ToTable("Person");
            e.HasIndex(x => x.ObjectGuid).IsUnique();
            e.Property(x => x.Sid).HasMaxLength(SidLength).IsUnicode(false);
            e.HasIndex(x => x.Sid).IsUnique();
            e.Property(x => x.DisplayName).HasMaxLength(NameLength).UseCollation(CaseInsensitive);
            e.Property(x => x.Mail).HasMaxLength(320);
            e.Property(x => x.Department).HasMaxLength(NameLength);
        });
        modelBuilder.Entity<Assignment>(e =>
        {
            e.ToTable("Assignment", t => t.HasCheckConstraint(
                "CK_Assignment_Period", "[EndedAt] IS NULL OR [EndedAt] >= [StartedAt]"));
            // The database itself guarantees one active responsible person for each instrument.
            e.HasIndex(x => x.InstrumentId).IsUnique().HasFilter("[EndedAt] IS NULL").HasDatabaseName("UX_Assignment_Active");
            e.HasIndex(x => new { x.InstrumentId, x.StartedAt });
            e.Property(x => x.PersonNameSnapshot).HasMaxLength(NameLength);
            e.Property(x => x.AssignedBy).HasMaxLength(NameLength);
            e.Property(x => x.StartedAt).HasPrecision(0);
            // Two changes at the same time: the second one finds the period already closed and is refused.
            e.Property(x => x.EndedAt).HasPrecision(0).IsConcurrencyToken();
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<Person>().WithMany().HasForeignKey(x => x.PersonId).OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureCalibrations(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<Calibration>(e =>
        {
            // 2 is the imported history, the only one where something may not have been recorded (brief §5.2).
            // ISNULL is needed: a check that compares with NULL is unknown, and SQL Server lets the row pass.
            e.ToTable("Calibration", t =>
            {
                t.HasCheckConstraint("CK_Calibration_Complete", "[Origin] = 2 OR ([InTolerance] IS NOT NULL AND [Suitable] IS NOT NULL AND [OperatorSid] IS NOT NULL)");
                t.HasCheckConstraint("CK_Calibration_Number", $"ISNULL([Number], 0) BETWEEN 1 AND {Calibration.MaximumNumber} OR ([Origin] = 2 AND [Number] IS NULL)");
                t.HasCheckConstraint("CK_Calibration_Notes", "[Origin] = 2 OR [InTolerance] = [Suitable] OR LEN(LTRIM(ISNULL([Notes], N''))) > 0");
            });
            e.Property(x => x.Notes).HasMaxLength(Calibration.NotesMaximumLength);
            e.Property(x => x.OperatorSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.OperatorName).HasMaxLength(NameLength);
            e.Property(x => x.LegacyId).HasMaxLength(100).UseCollation(CaseInsensitive);
            e.Property(x => x.CreatedAt).HasPrecision(0);
            e.HasIndex(x => x.RequestId).IsUnique();
            // EF Core leaves out the nulls: many imported calibrations may have no number.
            e.HasIndex(x => x.Number).IsUnique();
            e.HasIndex(x => x.LegacyId).IsUnique();
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
            // On the same day the last one recorded counts. The identifier alone does not tell: site and jobs take theirs in blocks.
            e.HasIndex(x => new { x.InstrumentId, x.Date, x.CreatedAt, x.Id })
                .IsDescending(false, true, true, true)
                .IncludeProperties(x => new { x.Suitable, x.InTolerance });
        });
        modelBuilder.Entity<CalibrationVoid>(e =>
        {
            e.ToTable("CalibrationVoid", t => t.HasCheckConstraint("CK_CalibrationVoid_Reason", "LEN(LTRIM([Reason])) > 0"));
            e.HasKey(x => x.CalibrationId);
            e.Property(x => x.CalibrationId).ValueGeneratedNever();
            e.Property(x => x.Reason).HasMaxLength(CalibrationVoid.ReasonMaximumLength);
            e.Property(x => x.VoidedBy).HasMaxLength(NameLength);
            e.Property(x => x.VoidedAt).HasPrecision(0);
            e.HasOne<Calibration>().WithOne(x => x.Void).HasForeignKey<CalibrationVoid>(x => x.CalibrationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<CalibrationDocument>(e =>
        {
            e.ToTable("CalibrationDocument", t => t.HasCheckConstraint("CK_CalibrationDocument_Number", "[Number] > 0"));
            e.HasKey(x => new { x.CalibrationId, x.Number });
            // The same document twice in one calibration is always a mistake, and the import recognizes by this what it has already done.
            e.HasIndex(x => new { x.CalibrationId, x.Sha256 }).IsUnique();
            e.Property(x => x.FileName).HasMaxLength(CalibrationDocument.FileNameMaximumLength);
            e.Property(x => x.ContentType).HasMaxLength(100);
            e.Property(x => x.Sha256).HasColumnType("binary(32)");
            // Declared only to create the column. IDocumentStore is the only code that reads or writes it.
            e.Property<byte[]>("Content").HasColumnType("varbinary(max)").IsRequired();
            e.HasOne<Calibration>().WithMany().HasForeignKey(x => x.CalibrationId)
                .OnDelete(DeleteBehavior.Restrict);
        });
    }

    private static void ConfigureSystem(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<CalibrationNumber>(e =>
        {
            e.ToTable("CalibrationNumber");
            e.HasKey(x => x.Number);
            e.Property(x => x.Number).ValueGeneratedNever();
            e.Property(x => x.PersonSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.ReservedUntil).HasPrecision(0);
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<Setting>(e =>
        {
            e.ToTable("Setting", t => t.HasCheckConstraint("CK_Setting_Json", "ISJSON([Value]) = 1"));
            e.HasKey(x => x.Section);
            e.Property(x => x.Section).HasMaxLength(50);
            e.Property(x => x.ChangedBy).HasMaxLength(NameLength);
            e.Property(x => x.ChangedAt).HasPrecision(0);
            e.Property(x => x.RowVersion).IsRowVersion();
        });
        modelBuilder.Entity<RoleMapping>(e =>
        {
            // 4 is Administrator: that group lives in host.json and must not be grantable from the database.
            e.ToTable("RoleMapping", t => t.HasCheckConstraint("CK_RoleMapping_Role", "[Role] BETWEEN 1 AND 3"));
            e.HasKey(x => x.Role);
            e.Property(x => x.Role).ValueGeneratedNever();
            e.Property(x => x.GroupSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.GroupName).HasMaxLength(NameLength);
        });
        modelBuilder.Entity<Installation>(e =>
        {
            e.ToTable("Installation", "ops", t =>
            {
                t.HasCheckConstraint("CK_Installation_Single", "[Id] = 1");
                t.HasCheckConstraint("CK_Installation_Settings", "[ServerSettings] IS NULL OR ISJSON([ServerSettings]) = 1");
            });
            e.Property(x => x.Id).ValueGeneratedNever();
            e.Property(x => x.ActiveHost).HasMaxLength(255).UseCollation(CaseInsensitive);
            e.Property(x => x.MaintenanceMessage).HasMaxLength(SetMaintenance.MessageMaximumLength);
            e.Property(x => x.RetiredAt).HasPrecision(0);
        });
        modelBuilder.Entity<JobRun>(e =>
        {
            e.ToTable("JobRun", "ops");
            e.Property(x => x.Command).HasMaxLength(50);
            e.Property(x => x.StartedAt).HasPrecision(0);
            e.Property(x => x.EndedAt).HasPrecision(0);
            e.HasIndex(x => new { x.Command, x.StartedAt }).IsDescending(false, true);
        });
        modelBuilder.Entity<AuditEntry>(e =>
        {
            e.ToTable("Entry", "audit");
            e.Property(x => x.Id).UseHiLo("EntryIds", "audit");
            e.Property(x => x.At).HasPrecision(3);
            e.Property(x => x.ActorSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.ActorName).HasMaxLength(NameLength);
            e.Property(x => x.Operation).HasMaxLength(50).IsUnicode(false);
            e.Property(x => x.Entity).HasMaxLength(50).IsUnicode(false);
            e.Property(x => x.EntityId).HasMaxLength(100);
            e.Property(x => x.RequestId).HasMaxLength(100);
            e.HasIndex(x => new { x.At, x.Id }).IsDescending(); // The order of the page: with the instant alone the whole table would be sorted.
            e.HasIndex(x => new { x.Entity, x.EntityId, x.At });
            e.HasIndex(x => new { x.ActorName, x.At, x.Id }).IsDescending(false, true, true);
        });
    }

    private static void ConfigureMailAndExport(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<ExportTemplateRow>(e =>
        {
            e.ToTable("ExportTemplate", t => t.HasCheckConstraint("CK_ExportTemplate_Definition", "ISJSON([Definition]) = 1"));
            e.Property(x => x.Name).HasMaxLength(SaveTemplate.NameMaximumLength).UseCollation(CaseInsensitive);
            e.Property(x => x.OwnerSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.OwnerName).HasMaxLength(NameLength);
            e.Property(x => x.SavedAt).HasPrecision(0);
            e.Property(x => x.RowVersion).IsRowVersion();
            e.HasIndex(x => new { x.OwnerSid, x.Name }).IsUnique().HasFilter("[IsShared] = 0").HasDatabaseName("UX_ExportTemplate_Own");
            e.HasIndex(x => x.Name).IsUnique().HasFilter("[IsShared] = 1").HasDatabaseName("UX_ExportTemplate_Shared");
        });
        modelBuilder.Entity<OutboxMail>(e =>
        {
            e.ToTable("OutboxMail", "ops", t => t.HasCheckConstraint("CK_OutboxMail_Content", "ISJSON([Content]) = 1"));
            e.Property(x => x.DedupKey).HasMaxLength(400).UseCollation(CaseInsensitive);
            e.HasIndex(x => x.DedupKey).IsUnique();
            e.Property(x => x.Recipient).HasMaxLength(320);
            e.Property(x => x.Subject).HasMaxLength(200);
            e.Property(x => x.LastError).HasMaxLength(500);
            // The site puts back what has failed while the jobs send what is waiting: nobody works on an old state.
            e.Property(x => x.State).IsConcurrencyToken();
            foreach (var time in (string[])[nameof(OutboxMail.CreatedAt), nameof(OutboxMail.FirstAttemptAt), nameof(OutboxMail.NextAttemptAt), nameof(OutboxMail.SentAt)])
            {
                e.Property(time).HasPrecision(0);
            }

            e.HasIndex(x => new { x.State, x.NextAttemptAt });
            e.HasIndex(x => x.CreatedAt).IsDescending();
        });
        modelBuilder.Entity<ReminderSent>(e =>
        {
            e.ToTable("ReminderSent", "ops");
            e.HasKey(x => new { x.InstrumentId, x.DueDate, x.ThresholdDays });
            e.Property(x => x.Address).HasMaxLength(320);
            e.Property(x => x.PreparedAt).HasPrecision(0);
            e.HasIndex(x => x.DueDate);
            e.HasOne<Instrument>().WithMany().HasForeignKey(x => x.InstrumentId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<DataProtectionKey>(e =>
        {
            e.ToTable("DataProtectionKey", "ops");
            e.Property(x => x.FriendlyName).HasMaxLength(200);
            e.Property(x => x.CreatedAt).HasPrecision(0);
        });
    }

    private static void ConfigureAppearance(ModelBuilder modelBuilder)
    {
        modelBuilder.Entity<AppearanceRow>(e =>
        {
            const string color = "LIKE '#[0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F]'";
            e.ToTable("Appearance", t => t.HasCheckConstraint(
                "CK_Appearance_Colors", $"[PrimaryColor] {color} AND [AccentColor] {color} AND [HeaderColor] {color}"));
            e.Property(x => x.AuthorSid).HasMaxLength(SidLength).IsUnicode(false);
            e.Property(x => x.PublishedBy).HasMaxLength(NameLength);
            e.Property(x => x.PublishedAt).HasPrecision(0);
            e.Property(x => x.AppName).HasMaxLength(AppearanceValues.AppNameMaximumLength);
            e.Property(x => x.CompanyName).HasMaxLength(AppearanceValues.CompanyNameMaximumLength);
            e.Property(x => x.FooterText).HasMaxLength(AppearanceValues.FooterMaximumLength);
            e.Property(x => x.PrimaryColor).HasMaxLength(7).IsUnicode(false);
            e.Property(x => x.AccentColor).HasMaxLength(7).IsUnicode(false);
            e.Property(x => x.HeaderColor).HasMaxLength(7).IsUnicode(false);
            // One draft for each administrator.
            e.HasIndex(x => x.AuthorSid).IsUnique().HasFilter("[PublishedAt] IS NULL").HasDatabaseName("UX_Appearance_Draft");
            e.HasOne<AppearanceImage>().WithMany().HasForeignKey(x => x.LogoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppearanceImage>().WithMany().HasForeignKey(x => x.DarkLogoId).OnDelete(DeleteBehavior.Restrict);
            e.HasOne<AppearanceImage>().WithMany().HasForeignKey(x => x.IconId).OnDelete(DeleteBehavior.Restrict);
        });
        modelBuilder.Entity<AppearanceImage>(e =>
        {
            e.ToTable("AppearanceImage");
            e.Property(x => x.Content).HasColumnType("varbinary(max)");
        });
        modelBuilder.Entity<UserPreference>(e =>
        {
            e.ToTable("UserPreference");
            e.HasKey(x => x.Sid);
            e.Property(x => x.Sid).HasMaxLength(SidLength).IsUnicode(false);
        });
    }

    private static void UniqueText<T>(
        EntityTypeBuilder<T> entity, System.Linq.Expressions.Expression<Func<T, string>> property, int length)
        where T : class
    {
        entity.Property(property).HasMaxLength(length).UseCollation(CaseInsensitive);
        entity.HasIndex(System.Linq.Expressions.Expression.Lambda<Func<T, object?>>(property.Body, property.Parameters)).IsUnique();
    }

    private void PrepareToSave()
    {
        if (!ChangeTracker.HasChanges())
        {
            return;
        }

        var scope = Scope ?? throw new InvalidOperationException("Changes can only be saved through IUnitOfWork.");
        AuditEntries.AddRange(AuditTrail.For(ChangeTracker, scope));
    }
}
