-- Local SQL Server Express 2022/2025. Run in the dedicated local application database.
-- Repeat-safe. Does not delete history, reset sequence or reassign StationId.
SET XACT_ABORT ON;
BEGIN TRANSACTION;
IF SCHEMA_ID(N'marking') IS NULL EXEC(N'CREATE SCHEMA marking AUTHORIZATION dbo');
IF OBJECT_ID(N'marking.station_settings',N'U') IS NULL
CREATE TABLE marking.station_settings(id int PRIMARY KEY CHECK(id=1),station_id nvarchar(64) NOT NULL,schema_version int NOT NULL);
IF OBJECT_ID(N'marking.equipment_settings',N'U') IS NULL
CREATE TABLE marking.equipment_settings(
 id int PRIMARY KEY CHECK(id=1) REFERENCES marking.station_settings(id),
 line_number int NOT NULL CHECK(line_number BETWEEN 1 AND 999999),
 devices_json nvarchar(max) NOT NULL CHECK(ISJSON(devices_json)=1 AND LEFT(LTRIM(devices_json),1)=N'[' AND DATALENGTH(devices_json)<=131072),
 revision bigint NOT NULL CHECK(revision>0),updated_utc datetime2(7) NOT NULL);
IF OBJECT_ID(N'marking.product_cache',N'U') IS NULL
CREATE TABLE marking.product_cache(code nvarchar(64) COLLATE Latin1_General_100_BIN2 PRIMARY KEY,payload nvarchar(max) NOT NULL CHECK(ISJSON(payload)=1),cached_utc datetime2(7) NOT NULL);
IF OBJECT_ID(N'marking.unit_cache',N'U') IS NULL
CREATE TABLE marking.unit_cache(kind int NOT NULL CHECK(kind IN(0,1)),unit_number nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
 payload nvarchar(max) NOT NULL CHECK(ISJSON(payload)=1),cached_utc datetime2(7) NOT NULL,PRIMARY KEY(kind,unit_number));
IF OBJECT_ID(N'marking.requests',N'U') IS NULL
CREATE TABLE marking.requests(request_key nvarchar(200) COLLATE Latin1_General_100_BIN2 PRIMARY KEY,stage int NOT NULL CHECK(stage BETWEEN 0 AND 4),updated_utc datetime2(7) NOT NULL);
IF OBJECT_ID(N'marking.job_sequence',N'SO') IS NULL
EXEC(N'CREATE SEQUENCE marking.job_sequence AS bigint START WITH 1 INCREMENT BY 1 MINVALUE 1 MAXVALUE 4294967295 NO CYCLE NO CACHE');
IF OBJECT_ID(N'marking.print_jobs',N'U') IS NULL
CREATE TABLE marking.print_jobs(
 id uniqueidentifier PRIMARY KEY,station_id nvarchar(64) NOT NULL,request_key nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
 marker int NOT NULL CHECK(marker BETWEEN 0 AND 2),unit_json nvarchar(max) NOT NULL CHECK(ISJSON(unit_json)=1),
 job_sequence bigint NOT NULL UNIQUE CHECK(job_sequence BETWEEN 1 AND 4294967295),stage int NOT NULL CHECK(stage BETWEEN 0 AND 6),
 revision bigint NOT NULL DEFAULT(1) CHECK(revision>0),synced_revision bigint NOT NULL DEFAULT(0),
 created_utc datetime2(7) NOT NULL,updated_utc datetime2(7) NOT NULL,sent_utc datetime2(7) NULL,printed_utc datetime2(7) NULL,applied_utc datetime2(7) NULL,error nvarchar(2000) NULL,
 qr_code nvarchar(2048) NULL,
 sent bit NOT NULL CONSTRAINT DF_marking_print_jobs_sent DEFAULT(0),
 manual_applied bit NOT NULL CONSTRAINT DF_marking_print_jobs_manual_applied DEFAULT(0),
 UNIQUE(request_key,marker),CHECK(synced_revision>=0 AND synced_revision<=revision));
IF COL_LENGTH(N'marking.print_jobs',N'qr_code') IS NULL
 ALTER TABLE marking.print_jobs ADD qr_code nvarchar(2048) NULL;
IF COL_LENGTH(N'marking.print_jobs',N'sent') IS NULL
 ALTER TABLE marking.print_jobs ADD sent bit NOT NULL CONSTRAINT DF_marking_print_jobs_sent_upgrade DEFAULT(0);
IF COL_LENGTH(N'marking.print_jobs',N'manual_applied') IS NULL
 ALTER TABLE marking.print_jobs ADD manual_applied bit NOT NULL CONSTRAINT DF_marking_print_jobs_manual_applied_upgrade DEFAULT(0);
IF COL_LENGTH(N'marking.print_jobs',N'retry_root') IS NULL
 ALTER TABLE marking.print_jobs ADD retry_root uniqueidentifier NULL;
IF COL_LENGTH(N'marking.print_jobs',N'application_attempt') IS NULL
 ALTER TABLE marking.print_jobs ADD application_attempt int NOT NULL CONSTRAINT DF_application_attempt DEFAULT(1);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'marking.print_jobs') AND name=N'ix_application_attempt')
 EXEC(N'CREATE UNIQUE INDEX ix_application_attempt ON marking.print_jobs(retry_root,application_attempt) WHERE retry_root IS NOT NULL');
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'marking.print_jobs') AND name=N'ix_print_jobs_pending')
 CREATE INDEX ix_print_jobs_pending ON marking.print_jobs(updated_utc,id) INCLUDE(revision,synced_revision);
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'marking.print_jobs') AND name=N'ix_print_jobs_history')
 CREATE INDEX ix_print_jobs_history ON marking.print_jobs(created_utc DESC);
IF OBJECT_ID(N'marking.print_artifacts',N'U') IS NULL
CREATE TABLE marking.print_artifacts(
 job_id uniqueidentifier PRIMARY KEY REFERENCES marking.print_jobs(id),
 metadata nvarchar(max) NOT NULL CHECK(ISJSON(metadata)=1 AND DATALENGTH(metadata)<=2097152),
 prn varbinary(max) NOT NULL CHECK(DATALENGTH(prn) BETWEEN 1 AND 16777216),
 png varbinary(max) NULL CHECK(png IS NULL OR DATALENGTH(png) BETWEEN 24 AND 4194304));
IF OBJECT_ID(N'marking.articles',N'U') IS NULL
CREATE TABLE marking.articles(
 [LabelTemplate] nvarchar(100) NULL,
 [BatchNumber] int NULL,
 [BatchDate] date NULL,
 [QREnabled] int NULL,
 [QRSiteAddress] nvarchar(15) NULL,
 [QRManufacturer] nvarchar(2) NULL,
 [EANCodeSingle] nvarchar(13) NULL,
 [EANCodeGroup] nvarchar(13) NULL,
 [SinglePackQuantity] int NULL,
 [GroupPackQuantity] int NULL,
 [ProductCode] nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY CHECK(LEN(LTRIM(RTRIM([ProductCode]))) BETWEEN 1 AND 8),
 [ProductEKN] nvarchar(6) NULL,
 [ProductCategory] nvarchar(100) NULL,
 [ProductMark] nvarchar(100) NULL,
 [ProductType] nvarchar(100) NULL,
 [Standart] nvarchar(100) NULL,
 [StandartNotify] nvarchar(100) NULL,
 [RollDimensions] nvarchar(20) NULL,
 [ProductMaterial] nvarchar(250) NULL,
 [Mass1sqm] nvarchar(5) NULL,
 [PalletNotify] nvarchar(250) NULL,
 [ProductCategoryEN] nvarchar(100) NULL,
 [ProductMarkEN] nvarchar(100) NULL,
 [ProductTypeEN] nvarchar(50) NULL,
 [StandartEN] nvarchar(100) NULL,
 [StandartNotifyEN] nvarchar(100) NULL,
 [ProductMaterialEN] nvarchar(250) NULL,
 [PalletNotifyEN] nvarchar(250) NULL,
 [ExpDate] nvarchar(15) NULL,
 [ExpDateEN] nvarchar(150) NULL,
 cached_utc datetime2(7) NOT NULL,
 local_fields nvarchar(max) NOT NULL DEFAULT(N'{}') CHECK(ISJSON(local_fields)=1 AND LEFT(LTRIM(local_fields),1)=N'{'));
IF OBJECT_ID(N'dbo.LabelData',N'U') IS NULL
CREATE TABLE dbo.LabelData(
 [LabelTemplate] nvarchar(100) NULL,
 [BatchNumber] int NULL,
 [BatchDate] date NULL,
 [QREnabled] int NULL,
 [QRSiteAddress] nvarchar(15) NULL,
 [QRManufacturer] nvarchar(2) NULL,
 [EANCodeSingle] nvarchar(13) NULL,
 [EANCodeGroup] nvarchar(13) NULL,
 [SinglePackQuantity] int NULL,
 [GroupPackQuantity] int NULL,
 [ProductCode] nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY CHECK(LEN(LTRIM(RTRIM([ProductCode]))) BETWEEN 1 AND 8),
 [ProductEKN] nvarchar(6) NULL,
 [ProductCategory] nvarchar(100) NULL,
 [ProductMark] nvarchar(100) NULL,
 [ProductType] nvarchar(100) NULL,
 [Standart] nvarchar(100) NULL,
 [StandartNotify] nvarchar(100) NULL,
 [RollDimensions] nvarchar(20) NULL,
 [ProductMaterial] nvarchar(250) NULL,
 [Mass1sqm] nvarchar(5) NULL,
 [PalletNotify] nvarchar(250) NULL,
 [ProductCategoryEN] nvarchar(100) NULL,
 [ProductMarkEN] nvarchar(100) NULL,
 [ProductTypeEN] nvarchar(50) NULL,
 [StandartEN] nvarchar(100) NULL,
 [StandartNotifyEN] nvarchar(100) NULL,
 [ProductMaterialEN] nvarchar(250) NULL,
 [PalletNotifyEN] nvarchar(250) NULL,
 [ExpDate] nvarchar(15) NULL,
 [ExpDateEN] nvarchar(150) NULL,
 cached_utc datetime2(7) NOT NULL,
 local_fields nvarchar(max) NOT NULL DEFAULT(N'{}') CHECK(ISJSON(local_fields)=1 AND LEFT(LTRIM(local_fields),1)=N'{'));
IF COL_LENGTH(N'dbo.LabelData',N'QRErrorCorrection') IS NULL
 ALTER TABLE dbo.LabelData ADD [QRErrorCorrection] nvarchar(1) NULL;
-- A one-time, non-destructive migration from the previous local cache.
INSERT INTO dbo.LabelData ([LabelTemplate],[BatchNumber],[BatchDate],[QREnabled],[QRSiteAddress],[QRManufacturer],[EANCodeSingle],[EANCodeGroup],[SinglePackQuantity],[GroupPackQuantity],[ProductCode],[ProductEKN],[ProductCategory],[ProductMark],[ProductType],[Standart],[StandartNotify],[RollDimensions],[ProductMaterial],[Mass1sqm],[PalletNotify],[ProductCategoryEN],[ProductMarkEN],[ProductTypeEN],[StandartEN],[StandartNotifyEN],[ProductMaterialEN],[PalletNotifyEN],[ExpDate],[ExpDateEN],cached_utc,local_fields)
SELECT [LabelTemplate],[BatchNumber],[BatchDate],[QREnabled],[QRSiteAddress],[QRManufacturer],[EANCodeSingle],[EANCodeGroup],[SinglePackQuantity],[GroupPackQuantity],[ProductCode],[ProductEKN],[ProductCategory],[ProductMark],[ProductType],[Standart],[StandartNotify],[RollDimensions],[ProductMaterial],[Mass1sqm],[PalletNotify],[ProductCategoryEN],[ProductMarkEN],[ProductTypeEN],[StandartEN],[StandartNotifyEN],[ProductMaterialEN],[PalletNotifyEN],[ExpDate],[ExpDateEN],cached_utc,local_fields FROM marking.articles old
WHERE NOT EXISTS(SELECT 1 FROM dbo.LabelData dest WHERE dest.[ProductCode]=old.[ProductCode]);
IF DATABASE_PRINCIPAL_ID(N'packlabelling_runtime') IS NULL CREATE ROLE packlabelling_runtime AUTHORIZATION dbo;
GRANT SELECT,INSERT,UPDATE ON SCHEMA::marking TO packlabelling_runtime;
DENY DELETE ON SCHEMA::marking TO packlabelling_runtime;
GRANT SELECT,INSERT,UPDATE ON OBJECT::dbo.LabelData TO packlabelling_runtime;
DENY DELETE ON OBJECT::dbo.LabelData TO packlabelling_runtime;
DENY UPDATE,DELETE ON OBJECT::marking.print_artifacts TO packlabelling_runtime;
-- Sequence NEXT VALUE FOR requires UPDATE; schema-level grant above covers it.
COMMIT;

