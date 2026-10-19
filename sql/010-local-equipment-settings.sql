-- Upgrade an existing dedicated local PackLabelling SQL Server Express database.
-- Run as database administrator after stopping the equipment service.
-- Preserves StationId, credentials, jobs, history, sequences and existing network settings.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF OBJECT_ID(N'marking.station_settings',N'U') IS NULL
 THROW 51000,'Initialize the dedicated local database using sql/009-mssql-local.sql first.',1;
IF OBJECT_ID(N'marking.equipment_settings',N'U') IS NULL
CREATE TABLE marking.equipment_settings(
 id int PRIMARY KEY CHECK(id=1) REFERENCES marking.station_settings(id),
 line_number int NOT NULL CHECK(line_number BETWEEN 1 AND 999999),
 devices_json nvarchar(max) NOT NULL CHECK(ISJSON(devices_json)=1 AND LEFT(LTRIM(devices_json),1)=N'[' AND DATALENGTH(devices_json)<=131072),
 revision bigint NOT NULL CHECK(revision>0),updated_utc datetime2(7) NOT NULL);
-- Existing schema-level runtime grants apply automatically; no extra administrator rights.
COMMIT;
