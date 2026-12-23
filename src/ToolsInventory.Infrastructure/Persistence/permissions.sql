-- Database roles of the two service accounts (PROGETTAZIONE.md, section 2.4). Setup adds each account to its role.
-- Single batch, repeatable. DENY on a table prevails over GRANT on table, schema or database. It does NOT prevail over
-- a GRANT on single columns given later: never grant columns of the append-only tables.
IF DATABASE_PRINCIPAL_ID(N'ti_web') IS NULL CREATE ROLE ti_web;
IF DATABASE_PRINCIPAL_ID(N'ti_jobs') IS NULL CREATE ROLE ti_jobs;
IF DATABASE_PRINCIPAL_ID(N'ti_setup') IS NULL CREATE ROLE ti_setup;

-- Whoever runs Setup without other rights: only what the checks read
GRANT VIEW DEFINITION TO ti_setup;
GRANT SELECT ON ops.Installation TO ti_setup;
-- Enough to activate a server and to stop the writes, not to read or change the data
GRANT UPDATE ON ops.Installation (ActiveHost, ActivationEpoch, MaintenanceOn, MaintenanceMessage, RetiredAt, ServerSettings) TO ti_setup;
GRANT SELECT ON ops.JobRun TO ti_setup;
GRANT SELECT ON ops.MigrationHistory TO ti_setup;
GRANT SELECT ON audit.Entry TO ti_setup;
GRANT SELECT ON app.Instrument TO ti_setup;

-- Web site
GRANT SELECT, INSERT, UPDATE ON SCHEMA::app TO ti_web;
GRANT DELETE ON app.RoleMapping TO ti_web;
GRANT DELETE ON app.CalibrationNumber TO ti_web;
GRANT DELETE ON app.Appearance TO ti_web;
GRANT DELETE ON app.AppearanceImage TO ti_web;
GRANT DELETE ON app.ExportTemplate TO ti_web;
GRANT SELECT ON ops.Installation TO ti_web;
GRANT UPDATE ON ops.Installation (MaintenanceOn, MaintenanceMessage) TO ti_web;
GRANT SELECT ON ops.JobRun TO ti_web;
GRANT SELECT, INSERT, UPDATE ON ops.OutboxMail TO ti_web;
GRANT SELECT, INSERT ON ops.DataProtectionKey TO ti_web;
GRANT SELECT ON ops.MigrationHistory TO ti_web;
GRANT SELECT, INSERT ON audit.Entry TO ti_web;
GRANT UPDATE ON audit.EntryIds TO ti_web;

-- Scheduled jobs: read, align people, prepare and send mail, import the history
GRANT SELECT ON SCHEMA::app TO ti_jobs;
GRANT UPDATE ON app.Ids TO ti_jobs;
GRANT INSERT, UPDATE ON app.Person TO ti_jobs;
GRANT INSERT ON app.Instrument TO ti_jobs;
GRANT INSERT ON app.InstrumentType TO ti_jobs;
GRANT INSERT ON app.Department TO ti_jobs;
GRANT INSERT ON app.Location TO ti_jobs;
GRANT INSERT ON app.Assignment TO ti_jobs;
GRANT INSERT ON app.InstrumentConditionChange TO ti_jobs;
GRANT INSERT ON app.Calibration TO ti_jobs;
GRANT INSERT ON app.CalibrationVoid TO ti_jobs;
GRANT INSERT ON app.CalibrationDocument TO ti_jobs;
GRANT SELECT ON ops.Installation TO ti_jobs;
GRANT SELECT ON ops.MigrationHistory TO ti_jobs;
GRANT SELECT, INSERT, UPDATE ON ops.JobRun TO ti_jobs;
GRANT SELECT, INSERT, UPDATE ON ops.OutboxMail TO ti_jobs;
GRANT SELECT, INSERT, UPDATE ON ops.ReminderSent TO ti_jobs;
GRANT SELECT ON ops.DataProtectionKey TO ti_jobs;
GRANT INSERT ON audit.Entry TO ti_jobs;
GRANT UPDATE ON audit.EntryIds TO ti_jobs;

-- Append only, whatever the code does
DENY UPDATE, DELETE ON audit.Entry TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.Calibration TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.CalibrationVoid TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.CalibrationDocument TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.InstrumentConditionChange TO ti_web, ti_jobs;
-- A period of responsibility can be closed, never rewritten
DENY DELETE ON app.Assignment TO ti_web, ti_jobs;
DENY UPDATE ON app.Assignment (Id, InstrumentId, PersonId, PersonNameSnapshot, StartedAt, AssignedBy) TO ti_web, ti_jobs;
