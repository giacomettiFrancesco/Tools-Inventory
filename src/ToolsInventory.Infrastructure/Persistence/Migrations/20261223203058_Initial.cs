using System;
using Microsoft.EntityFrameworkCore.Migrations;

#nullable disable

namespace ToolsInventory.Infrastructure.Persistence.Migrations
{
    /// <inheritdoc />
    public partial class Initial : Migration
    {
        /// <inheritdoc />
        protected override void Up(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.EnsureSchema(
                name: "app");

            migrationBuilder.EnsureSchema(
                name: "ops");

            migrationBuilder.EnsureSchema(
                name: "audit");

            migrationBuilder.CreateSequence(
                name: "EntryIds",
                schema: "audit",
                incrementBy: 10);

            migrationBuilder.CreateSequence(
                name: "Ids",
                schema: "app",
                incrementBy: 10);

            migrationBuilder.CreateTable(
                name: "AppearanceImage",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Format = table.Column<int>(type: "int", nullable: false),
                    Width = table.Column<int>(type: "int", nullable: false),
                    Height = table.Column<int>(type: "int", nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_AppearanceImage", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "DataProtectionKey",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    FriendlyName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Xml = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_DataProtectionKey", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Department",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Department", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Entry",
                schema: "audit",
                columns: table => new
                {
                    Id = table.Column<long>(type: "bigint", nullable: false),
                    At = table.Column<DateTime>(type: "datetime2(3)", precision: 3, nullable: false),
                    ActorSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    ActorName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Operation = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    Entity = table.Column<string>(type: "varchar(50)", unicode: false, maxLength: 50, nullable: false),
                    EntityId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Before = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    After = table.Column<string>(type: "nvarchar(max)", nullable: true),
                    RequestId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Entry", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "ExportTemplate",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    OwnerSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    OwnerName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    IsShared = table.Column<bool>(type: "bit", nullable: false),
                    Definition = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    SavedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ExportTemplate", x => x.Id);
                    table.CheckConstraint("CK_ExportTemplate_Definition", "ISJSON([Definition]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "Installation",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<byte>(type: "tinyint", nullable: false),
                    InstallationId = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    IsTestCopy = table.Column<bool>(type: "bit", nullable: false),
                    ActiveHost = table.Column<string>(type: "nvarchar(255)", maxLength: 255, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    ActivationEpoch = table.Column<int>(type: "int", nullable: false),
                    MaintenanceOn = table.Column<bool>(type: "bit", nullable: false),
                    MaintenanceMessage = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true),
                    RetiredAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    ServerSettings = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Installation", x => x.Id);
                    table.CheckConstraint("CK_Installation_Settings", "[ServerSettings] IS NULL OR ISJSON([ServerSettings]) = 1");
                    table.CheckConstraint("CK_Installation_Single", "[Id] = 1");
                });

            migrationBuilder.CreateTable(
                name: "InstrumentType",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    DefaultIntervalMonths = table.Column<int>(type: "int", nullable: true),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstrumentType", x => x.Id);
                    table.CheckConstraint("CK_InstrumentType_Interval", "[DefaultIntervalMonths] IS NULL OR [DefaultIntervalMonths] BETWEEN 1 AND 120");
                });

            migrationBuilder.CreateTable(
                name: "JobRun",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Command = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    Succeeded = table.Column<bool>(type: "bit", nullable: true),
                    Counters = table.Column<string>(type: "nvarchar(max)", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_JobRun", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "Location",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Name = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    IsActive = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Location", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "OutboxMail",
                schema: "ops",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Kind = table.Column<int>(type: "int", nullable: false),
                    DedupKey = table.Column<string>(type: "nvarchar(400)", maxLength: 400, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    Recipient = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    Subject = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    Content = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    MessageKey = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    State = table.Column<int>(type: "int", nullable: false),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    FirstAttemptAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    NextAttemptAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    SentAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    Attempts = table.Column<int>(type: "int", nullable: false),
                    LastError = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_OutboxMail", x => x.Id);
                    table.CheckConstraint("CK_OutboxMail_Content", "ISJSON([Content]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "Person",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    ObjectGuid = table.Column<Guid>(type: "uniqueidentifier", nullable: false),
                    Sid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    DisplayName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    Mail = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: true),
                    Department = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    AccountState = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Person", x => x.Id);
                });

            migrationBuilder.CreateTable(
                name: "RoleMapping",
                schema: "app",
                columns: table => new
                {
                    Role = table.Column<int>(type: "int", nullable: false),
                    GroupSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    GroupName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_RoleMapping", x => x.Role);
                    table.CheckConstraint("CK_RoleMapping_Role", "[Role] BETWEEN 1 AND 3");
                });

            migrationBuilder.CreateTable(
                name: "Setting",
                schema: "app",
                columns: table => new
                {
                    Section = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false),
                    Value = table.Column<string>(type: "nvarchar(max)", nullable: false),
                    Secret = table.Column<byte[]>(type: "varbinary(max)", nullable: true),
                    ChangedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Setting", x => x.Section);
                    table.CheckConstraint("CK_Setting_Json", "ISJSON([Value]) = 1");
                });

            migrationBuilder.CreateTable(
                name: "UserPreference",
                schema: "app",
                columns: table => new
                {
                    Sid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    Theme = table.Column<int>(type: "int", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_UserPreference", x => x.Sid);
                });

            migrationBuilder.CreateTable(
                name: "Appearance",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    AuthorSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: false),
                    PublishedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    PublishedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    AppName = table.Column<string>(type: "nvarchar(40)", maxLength: 40, nullable: false),
                    CompanyName = table.Column<string>(type: "nvarchar(80)", maxLength: 80, nullable: true),
                    PrimaryColor = table.Column<string>(type: "varchar(7)", unicode: false, maxLength: 7, nullable: false),
                    AccentColor = table.Column<string>(type: "varchar(7)", unicode: false, maxLength: 7, nullable: false),
                    HeaderColor = table.Column<string>(type: "varchar(7)", unicode: false, maxLength: 7, nullable: false),
                    Font = table.Column<int>(type: "int", nullable: false),
                    DefaultTheme = table.Column<int>(type: "int", nullable: false),
                    FooterText = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    LogoId = table.Column<int>(type: "int", nullable: true),
                    DarkLogoId = table.Column<int>(type: "int", nullable: true),
                    IconId = table.Column<int>(type: "int", nullable: true)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Appearance", x => x.Id);
                    table.CheckConstraint("CK_Appearance_Colors", "[PrimaryColor] LIKE '#[0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F]' AND [AccentColor] LIKE '#[0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F]' AND [HeaderColor] LIKE '#[0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F][0-9A-F]'");
                    table.ForeignKey(
                        name: "FK_Appearance_AppearanceImage_DarkLogoId",
                        column: x => x.DarkLogoId,
                        principalSchema: "app",
                        principalTable: "AppearanceImage",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Appearance_AppearanceImage_IconId",
                        column: x => x.IconId,
                        principalSchema: "app",
                        principalTable: "AppearanceImage",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Appearance_AppearanceImage_LogoId",
                        column: x => x.LogoId,
                        principalSchema: "app",
                        principalTable: "AppearanceImage",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Instrument",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    Code = table.Column<string>(type: "nvarchar(50)", maxLength: 50, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    Description = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false, collation: "Latin1_General_100_CI_AS"),
                    Manufacturer = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    Model = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    Serial = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    Range = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    Resolution = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    Notes = table.Column<string>(type: "nvarchar(4000)", maxLength: 4000, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    TypeId = table.Column<int>(type: "int", nullable: false),
                    DepartmentId = table.Column<int>(type: "int", nullable: false),
                    LocationId = table.Column<int>(type: "int", nullable: false),
                    SubjectToCalibration = table.Column<bool>(type: "bit", nullable: false),
                    IntervalMonths = table.Column<int>(type: "int", nullable: true),
                    FirstDueDate = table.Column<DateOnly>(type: "date", nullable: true),
                    Condition = table.Column<int>(type: "int", nullable: false),
                    ConditionSince = table.Column<DateOnly>(type: "date", nullable: true),
                    ConditionNote = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    LegacyId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    RowVersion = table.Column<byte[]>(type: "rowversion", rowVersion: true, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Instrument", x => x.Id);
                    table.CheckConstraint("CK_Instrument_Interval", "([SubjectToCalibration] = 0 OR [IntervalMonths] IS NOT NULL) AND ([IntervalMonths] IS NULL OR [IntervalMonths] BETWEEN 1 AND 120)");
                    table.ForeignKey(
                        name: "FK_Instrument_Department_DepartmentId",
                        column: x => x.DepartmentId,
                        principalSchema: "app",
                        principalTable: "Department",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Instrument_InstrumentType_TypeId",
                        column: x => x.TypeId,
                        principalSchema: "app",
                        principalTable: "InstrumentType",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Instrument_Location_LocationId",
                        column: x => x.LocationId,
                        principalSchema: "app",
                        principalTable: "Location",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Assignment",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    InstrumentId = table.Column<int>(type: "int", nullable: false),
                    PersonId = table.Column<int>(type: "int", nullable: false),
                    PersonNameSnapshot = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    StartedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    EndedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: true),
                    AssignedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Assignment", x => x.Id);
                    table.CheckConstraint("CK_Assignment_Period", "[EndedAt] IS NULL OR [EndedAt] >= [StartedAt]");
                    table.ForeignKey(
                        name: "FK_Assignment_Instrument_InstrumentId",
                        column: x => x.InstrumentId,
                        principalSchema: "app",
                        principalTable: "Instrument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                    table.ForeignKey(
                        name: "FK_Assignment_Person_PersonId",
                        column: x => x.PersonId,
                        principalSchema: "app",
                        principalTable: "Person",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "Calibration",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    InstrumentId = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: true),
                    Date = table.Column<DateOnly>(type: "date", nullable: false),
                    InTolerance = table.Column<bool>(type: "bit", nullable: true),
                    Suitable = table.Column<bool>(type: "bit", nullable: true),
                    Notes = table.Column<string>(type: "nvarchar(2000)", maxLength: 2000, nullable: true),
                    OperatorSid = table.Column<string>(type: "varchar(184)", unicode: false, maxLength: 184, nullable: true),
                    OperatorName = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: true),
                    Origin = table.Column<int>(type: "int", nullable: false),
                    LegacyId = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: true, collation: "Latin1_General_100_CI_AS"),
                    RequestId = table.Column<Guid>(type: "uniqueidentifier", nullable: true),
                    CreatedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_Calibration", x => x.Id);
                    table.CheckConstraint("CK_Calibration_Complete", "[Origin] = 2 OR ([InTolerance] IS NOT NULL AND [Suitable] IS NOT NULL AND [OperatorSid] IS NOT NULL)");
                    table.CheckConstraint("CK_Calibration_Notes", "[Origin] = 2 OR [InTolerance] = [Suitable] OR LEN(LTRIM(ISNULL([Notes], N''))) > 0");
                    table.CheckConstraint("CK_Calibration_Number", "ISNULL([Number], 0) BETWEEN 1 AND 9999999 OR ([Origin] = 2 AND [Number] IS NULL)");
                    table.ForeignKey(
                        name: "FK_Calibration_Instrument_InstrumentId",
                        column: x => x.InstrumentId,
                        principalSchema: "app",
                        principalTable: "Instrument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "InstrumentConditionChange",
                schema: "app",
                columns: table => new
                {
                    Id = table.Column<int>(type: "int", nullable: false),
                    InstrumentId = table.Column<int>(type: "int", nullable: false),
                    From = table.Column<int>(type: "int", nullable: false),
                    To = table.Column<int>(type: "int", nullable: false),
                    Since = table.Column<DateOnly>(type: "date", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    ChangedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    ChangedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_InstrumentConditionChange", x => x.Id);
                    table.CheckConstraint("CK_InstrumentConditionChange_Reason", "LEN(LTRIM([Reason])) > 0");
                    table.ForeignKey(
                        name: "FK_InstrumentConditionChange_Instrument_InstrumentId",
                        column: x => x.InstrumentId,
                        principalSchema: "app",
                        principalTable: "Instrument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "ReminderSent",
                schema: "ops",
                columns: table => new
                {
                    InstrumentId = table.Column<int>(type: "int", nullable: false),
                    DueDate = table.Column<DateOnly>(type: "date", nullable: false),
                    ThresholdDays = table.Column<int>(type: "int", nullable: false),
                    PreparedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false),
                    Address = table.Column<string>(type: "nvarchar(320)", maxLength: 320, nullable: false),
                    IsSuppressed = table.Column<bool>(type: "bit", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_ReminderSent", x => new { x.InstrumentId, x.DueDate, x.ThresholdDays });
                    table.ForeignKey(
                        name: "FK_ReminderSent_Instrument_InstrumentId",
                        column: x => x.InstrumentId,
                        principalSchema: "app",
                        principalTable: "Instrument",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CalibrationDocument",
                schema: "app",
                columns: table => new
                {
                    CalibrationId = table.Column<int>(type: "int", nullable: false),
                    Number = table.Column<int>(type: "int", nullable: false),
                    FileName = table.Column<string>(type: "nvarchar(260)", maxLength: 260, nullable: false),
                    ContentType = table.Column<string>(type: "nvarchar(100)", maxLength: 100, nullable: false),
                    Size = table.Column<long>(type: "bigint", nullable: false),
                    Sha256 = table.Column<byte[]>(type: "binary(32)", nullable: false),
                    Content = table.Column<byte[]>(type: "varbinary(max)", nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalibrationDocument", x => new { x.CalibrationId, x.Number });
                    table.CheckConstraint("CK_CalibrationDocument_Number", "[Number] > 0");
                    table.ForeignKey(
                        name: "FK_CalibrationDocument_Calibration_CalibrationId",
                        column: x => x.CalibrationId,
                        principalSchema: "app",
                        principalTable: "Calibration",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateTable(
                name: "CalibrationVoid",
                schema: "app",
                columns: table => new
                {
                    CalibrationId = table.Column<int>(type: "int", nullable: false),
                    Reason = table.Column<string>(type: "nvarchar(500)", maxLength: 500, nullable: false),
                    VoidedBy = table.Column<string>(type: "nvarchar(200)", maxLength: 200, nullable: false),
                    VoidedAt = table.Column<DateTime>(type: "datetime2(0)", precision: 0, nullable: false)
                },
                constraints: table =>
                {
                    table.PrimaryKey("PK_CalibrationVoid", x => x.CalibrationId);
                    table.CheckConstraint("CK_CalibrationVoid_Reason", "LEN(LTRIM([Reason])) > 0");
                    table.ForeignKey(
                        name: "FK_CalibrationVoid_Calibration_CalibrationId",
                        column: x => x.CalibrationId,
                        principalSchema: "app",
                        principalTable: "Calibration",
                        principalColumn: "Id",
                        onDelete: ReferentialAction.Restrict);
                });

            migrationBuilder.CreateIndex(
                name: "IX_Appearance_DarkLogoId",
                schema: "app",
                table: "Appearance",
                column: "DarkLogoId");

            migrationBuilder.CreateIndex(
                name: "IX_Appearance_IconId",
                schema: "app",
                table: "Appearance",
                column: "IconId");

            migrationBuilder.CreateIndex(
                name: "IX_Appearance_LogoId",
                schema: "app",
                table: "Appearance",
                column: "LogoId");

            migrationBuilder.CreateIndex(
                name: "UX_Appearance_Draft",
                schema: "app",
                table: "Appearance",
                column: "AuthorSid",
                unique: true,
                filter: "[PublishedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Assignment_InstrumentId_StartedAt",
                schema: "app",
                table: "Assignment",
                columns: new[] { "InstrumentId", "StartedAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Assignment_PersonId",
                schema: "app",
                table: "Assignment",
                column: "PersonId");

            migrationBuilder.CreateIndex(
                name: "UX_Assignment_Active",
                schema: "app",
                table: "Assignment",
                column: "InstrumentId",
                unique: true,
                filter: "[EndedAt] IS NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Calibration_InstrumentId_Date_CreatedAt_Id",
                schema: "app",
                table: "Calibration",
                columns: new[] { "InstrumentId", "Date", "CreatedAt", "Id" },
                descending: new[] { false, true, true, true })
                .Annotation("SqlServer:Include", new[] { "Suitable", "InTolerance" });

            migrationBuilder.CreateIndex(
                name: "IX_Calibration_LegacyId",
                schema: "app",
                table: "Calibration",
                column: "LegacyId",
                unique: true,
                filter: "[LegacyId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Calibration_Number",
                schema: "app",
                table: "Calibration",
                column: "Number",
                unique: true,
                filter: "[Number] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Calibration_RequestId",
                schema: "app",
                table: "Calibration",
                column: "RequestId",
                unique: true,
                filter: "[RequestId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_CalibrationDocument_CalibrationId_Sha256",
                schema: "app",
                table: "CalibrationDocument",
                columns: new[] { "CalibrationId", "Sha256" },
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Department_Name",
                schema: "app",
                table: "Department",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Entry_At",
                schema: "audit",
                table: "Entry",
                column: "At",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_Entry_Entity_EntityId_At",
                schema: "audit",
                table: "Entry",
                columns: new[] { "Entity", "EntityId", "At" });

            migrationBuilder.CreateIndex(
                name: "UX_ExportTemplate_Own",
                schema: "app",
                table: "ExportTemplate",
                columns: new[] { "OwnerSid", "Name" },
                unique: true,
                filter: "[IsShared] = 0");

            migrationBuilder.CreateIndex(
                name: "UX_ExportTemplate_Shared",
                schema: "app",
                table: "ExportTemplate",
                column: "Name",
                unique: true,
                filter: "[IsShared] = 1");

            migrationBuilder.CreateIndex(
                name: "IX_Instrument_Code",
                schema: "app",
                table: "Instrument",
                column: "Code",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Instrument_DepartmentId",
                schema: "app",
                table: "Instrument",
                column: "DepartmentId");

            migrationBuilder.CreateIndex(
                name: "IX_Instrument_LegacyId",
                schema: "app",
                table: "Instrument",
                column: "LegacyId",
                unique: true,
                filter: "[LegacyId] IS NOT NULL");

            migrationBuilder.CreateIndex(
                name: "IX_Instrument_LocationId",
                schema: "app",
                table: "Instrument",
                column: "LocationId");

            migrationBuilder.CreateIndex(
                name: "IX_Instrument_TypeId",
                schema: "app",
                table: "Instrument",
                column: "TypeId");

            migrationBuilder.CreateIndex(
                name: "IX_InstrumentConditionChange_InstrumentId",
                schema: "app",
                table: "InstrumentConditionChange",
                column: "InstrumentId");

            migrationBuilder.CreateIndex(
                name: "IX_InstrumentType_Name",
                schema: "app",
                table: "InstrumentType",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_JobRun_Command_StartedAt",
                schema: "ops",
                table: "JobRun",
                columns: new[] { "Command", "StartedAt" },
                descending: new[] { false, true });

            migrationBuilder.CreateIndex(
                name: "IX_Location_Name",
                schema: "app",
                table: "Location",
                column: "Name",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMail_CreatedAt",
                schema: "ops",
                table: "OutboxMail",
                column: "CreatedAt",
                descending: new bool[0]);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMail_DedupKey",
                schema: "ops",
                table: "OutboxMail",
                column: "DedupKey",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_OutboxMail_State_NextAttemptAt",
                schema: "ops",
                table: "OutboxMail",
                columns: new[] { "State", "NextAttemptAt" });

            migrationBuilder.CreateIndex(
                name: "IX_Person_ObjectGuid",
                schema: "app",
                table: "Person",
                column: "ObjectGuid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_Person_Sid",
                schema: "app",
                table: "Person",
                column: "Sid",
                unique: true);

            migrationBuilder.CreateIndex(
                name: "IX_ReminderSent_DueDate",
                schema: "ops",
                table: "ReminderSent",
                column: "DueDate");
        }

        /// <inheritdoc />
        protected override void Down(MigrationBuilder migrationBuilder)
        {
            migrationBuilder.DropTable(
                name: "Appearance",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Assignment",
                schema: "app");

            migrationBuilder.DropTable(
                name: "CalibrationDocument",
                schema: "app");

            migrationBuilder.DropTable(
                name: "CalibrationVoid",
                schema: "app");

            migrationBuilder.DropTable(
                name: "DataProtectionKey",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "Entry",
                schema: "audit");

            migrationBuilder.DropTable(
                name: "ExportTemplate",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Installation",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "InstrumentConditionChange",
                schema: "app");

            migrationBuilder.DropTable(
                name: "JobRun",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "OutboxMail",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "ReminderSent",
                schema: "ops");

            migrationBuilder.DropTable(
                name: "RoleMapping",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Setting",
                schema: "app");

            migrationBuilder.DropTable(
                name: "UserPreference",
                schema: "app");

            migrationBuilder.DropTable(
                name: "AppearanceImage",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Person",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Calibration",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Instrument",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Department",
                schema: "app");

            migrationBuilder.DropTable(
                name: "InstrumentType",
                schema: "app");

            migrationBuilder.DropTable(
                name: "Location",
                schema: "app");

            migrationBuilder.DropSequence(
                name: "EntryIds",
                schema: "audit");

            migrationBuilder.DropSequence(
                name: "Ids",
                schema: "app");
        }
    }
}
