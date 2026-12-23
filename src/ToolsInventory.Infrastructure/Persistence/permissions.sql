-- Database roles of the two service accounts (PROGETTAZIONE.md, section 2.4). Setup adds each account to its role.
-- Single batch, repeatable. DENY on a table prevails over GRANT on table, schema or database. It does NOT prevail over
-- a GRANT on single columns given later: never grant columns of the append-only tables.
IF DATABASE_PRINCIPAL_ID(N'ti_web') IS NULL CREATE ROLE ti_web;
IF DATABASE_PRINCIPAL_ID(N'ti_jobs') IS NULL CREATE ROLE ti_jobs;

-- Web site
GRANT SELECT, INSERT, UPDATE ON SCHEMA::app TO ti_web;
GRANT DELETE ON app.RoleMapping TO ti_web;
GRANT SELECT ON ops.Installation TO ti_web;
GRANT UPDATE ON ops.Installation (MaintenanceOn, MaintenanceMessage) TO ti_web;
GRANT SELECT ON ops.JobRun TO ti_web;
GRANT SELECT ON ops.MigrationHistory TO ti_web;
GRANT SELECT, INSERT ON audit.Entry TO ti_web;
GRANT UPDATE ON audit.EntryIds TO ti_web;

-- Scheduled jobs: read, align people, import the history
GRANT SELECT ON SCHEMA::app TO ti_jobs;
GRANT UPDATE ON app.Ids TO ti_jobs;
GRANT INSERT, UPDATE ON app.Person TO ti_jobs;
GRANT INSERT ON app.Instrument TO ti_jobs;
GRANT INSERT ON app.InstrumentType TO ti_jobs;
GRANT INSERT ON app.Department TO ti_jobs;
GRANT INSERT ON app.Location TO ti_jobs;
GRANT INSERT ON app.Assignment TO ti_jobs;
GRANT INSERT ON app.Calibration TO ti_jobs;
GRANT INSERT ON app.CalibrationVoid TO ti_jobs;
GRANT INSERT ON app.CalibrationDocument TO ti_jobs;
GRANT SELECT ON ops.Installation TO ti_jobs;
GRANT SELECT ON ops.MigrationHistory TO ti_jobs;
GRANT SELECT, INSERT, UPDATE ON ops.JobRun TO ti_jobs;
GRANT INSERT ON audit.Entry TO ti_jobs;
GRANT UPDATE ON audit.EntryIds TO ti_jobs;

-- Append only, whatever the code does
DENY UPDATE, DELETE ON audit.Entry TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.Calibration TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.CalibrationVoid TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.CalibrationDocument TO ti_web, ti_jobs;
DENY UPDATE, DELETE ON app.InstrumentConditionChange TO ti_web, ti_jobs;
