-- Local SQL Server Express 2022/2025. Run in the dedicated local application database.
-- Repeat-safe. Does not delete history, reset sequence or reassign StationId.
SET XACT_ABORT ON;
SET ANSI_NULLS ON;
SET QUOTED_IDENTIFIER ON;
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
IF OBJECT_ID(N'marking.winder_offers',N'U') IS NULL
CREATE TABLE marking.winder_offers(
 offer_key nvarchar(250) COLLATE Latin1_General_100_BIN2 PRIMARY KEY,
 unit_identity nvarchar(129) COLLATE Latin1_General_100_BIN2 NOT NULL,
 cycle_number bigint NOT NULL UNIQUE CHECK(cycle_number BETWEEN 1 AND 4294967295));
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
IF COL_LENGTH(N'marking.requests',N'unit_identity') IS NULL
BEGIN
 ALTER TABLE marking.requests ADD unit_identity nvarchar(64) NULL;
 EXEC(N';WITH JobIdentities AS (
     SELECT COALESCE(JSON_VALUE(unit_json,N''$.labelFields.__packlabelling_line_request'') COLLATE Latin1_General_100_BIN2,
         LEFT(request_key,COALESCE(NULLIF(CHARINDEX(N''/reset/'',request_key),0)-1,LEN(request_key)))) AS line_key,
         JSON_VALUE(unit_json,N''$.number'') AS unit_identity,
         job_sequence
     FROM marking.print_jobs WHERE marker=0
 ), FirstIdentity AS (
     SELECT line_key,unit_identity,ROW_NUMBER() OVER(PARTITION BY line_key ORDER BY job_sequence) AS ordinal
     FROM JobIdentities WHERE LEN(unit_identity) BETWEEN 1 AND 64
 )
 UPDATE r SET unit_identity=j.unit_identity
 FROM marking.requests r JOIN FirstIdentity j ON j.line_key=r.request_key AND j.ordinal=1;');
END;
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
IF OBJECT_ID(N'dbo.LabelData',N'U') IS NULL
CREATE TABLE dbo.LabelData(
 [LabelTemplate] nvarchar(100) NULL,
 [QREnabled] int NULL,
 [QRSiteAddress] nvarchar(15) NULL,
 [QRManufacturer] nvarchar(2) NULL,
 [EANCodeSingle] nvarchar(13) NULL,
 [EANCodeGroup] nvarchar(13) NULL,
 [SinglePackQuantity] int NULL,
 [GroupPackQuantity] int NULL,
 [ProductCode] nvarchar(8) COLLATE Latin1_General_100_BIN2 PRIMARY KEY CHECK(LEN(LTRIM(RTRIM([ProductCode]))) BETWEEN 1 AND 8),
 [ProductEKN] nvarchar(8) NULL,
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
IF COL_LENGTH(N'dbo.LabelData',N'PalletLabelTemplate') IS NULL
 ALTER TABLE dbo.LabelData ADD [PalletLabelTemplate] nvarchar(100) NULL;
-- Move batches and their confirmations out of the article cache in the same transaction.
IF OBJECT_ID(N'marking.batches',N'U') IS NULL
BEGIN
 CREATE TABLE marking.batches(
  id bigint IDENTITY PRIMARY KEY,
  product_ekn nvarchar(8) COLLATE Latin1_General_100_BIN2 NULL,
  product_code nvarchar(8) COLLATE Latin1_General_100_BIN2 NOT NULL,
  batch_number int NULL,
  batch_date date NULL,
  recorded_utc datetime2(7) NOT NULL,
  confirmation nvarchar(max) NULL CHECK(confirmation IS NULL OR ISJSON(confirmation)=1),
  is_active bit NOT NULL DEFAULT(0),
  CHECK(batch_number IS NOT NULL OR batch_date IS NOT NULL));
 CREATE UNIQUE INDEX ux_batches_ekn ON marking.batches(product_ekn,batch_date,batch_number) WHERE product_ekn IS NOT NULL;
 CREATE UNIQUE INDEX ux_batches_legacy ON marking.batches(product_code,batch_date,batch_number) WHERE product_ekn IS NULL;
 CREATE UNIQUE INDEX ux_batches_active ON marking.batches(is_active) WHERE is_active=1;
 CREATE INDEX ix_batches_recorded ON marking.batches(recorded_utc DESC,id DESC);
 CREATE TABLE #prior_batches(
  ekn nvarchar(8) COLLATE Latin1_General_100_BIN2, code nvarchar(8) COLLATE Latin1_General_100_BIN2 NOT NULL,
  number int, date date, cached datetime2(7) NOT NULL, confirmation nvarchar(max), active bit NOT NULL);
 IF COL_LENGTH(N'dbo.LabelData',N'BatchNumber') IS NOT NULL AND COL_LENGTH(N'dbo.LabelData',N'BatchDate') IS NOT NULL
  EXEC(N'INSERT #prior_batches
   SELECT NULLIF(LTRIM(RTRIM(ProductEKN)),N''''),ProductCode,BatchNumber,BatchDate,cached_utc,
     JSON_VALUE(local_fields,''$.__packlabelling_batch''),
     CASE WHEN JSON_VALUE(local_fields,''$.__packlabelling_active'')=N''1'' THEN 1 ELSE 0 END
   FROM dbo.LabelData WHERE BatchNumber IS NOT NULL OR BatchDate IS NOT NULL');
 IF OBJECT_ID(N'marking.articles',N'U') IS NOT NULL
 BEGIN
  EXEC(N'INSERT #prior_batches
   SELECT NULLIF(LTRIM(RTRIM(old.ProductEKN)),N''''),old.ProductCode,old.BatchNumber,old.BatchDate,old.cached_utc,
     JSON_VALUE(old.local_fields,''$.__packlabelling_batch''),
     CASE WHEN JSON_VALUE(old.local_fields,''$.__packlabelling_active'')=N''1'' THEN 1 ELSE 0 END
   FROM marking.articles old WHERE (old.BatchNumber IS NOT NULL OR old.BatchDate IS NOT NULL)
    AND NOT EXISTS(SELECT 1 FROM dbo.LabelData dest WHERE dest.ProductCode=old.ProductCode)');
  EXEC(N'INSERT INTO dbo.LabelData ([LabelTemplate],[QREnabled],[QRSiteAddress],[QRManufacturer],[EANCodeSingle],[EANCodeGroup],[SinglePackQuantity],[GroupPackQuantity],[ProductCode],[ProductEKN],[ProductCategory],[ProductMark],[ProductType],[Standart],[StandartNotify],[RollDimensions],[ProductMaterial],[Mass1sqm],[PalletNotify],[ProductCategoryEN],[ProductMarkEN],[ProductTypeEN],[StandartEN],[StandartNotifyEN],[ProductMaterialEN],[PalletNotifyEN],[ExpDate],[ExpDateEN],cached_utc,local_fields)
 SELECT [LabelTemplate],[QREnabled],[QRSiteAddress],[QRManufacturer],[EANCodeSingle],[EANCodeGroup],[SinglePackQuantity],[GroupPackQuantity],[ProductCode],[ProductEKN],[ProductCategory],[ProductMark],[ProductType],[Standart],[StandartNotify],[RollDimensions],[ProductMaterial],[Mass1sqm],[PalletNotify],[ProductCategoryEN],[ProductMarkEN],[ProductTypeEN],[StandartEN],[StandartNotifyEN],[ProductMaterialEN],[PalletNotifyEN],[ExpDate],[ExpDateEN],cached_utc,local_fields FROM marking.articles old
 WHERE NOT EXISTS(SELECT 1 FROM dbo.LabelData dest WHERE dest.[ProductCode]=old.[ProductCode])');
 END;
 ;WITH distinct_batches AS (
  SELECT *, ROW_NUMBER() OVER(PARTITION BY ekn,CASE WHEN ekn IS NULL THEN code END,number,date
    ORDER BY active DESC,cached DESC,code) AS duplicate_rank
  FROM #prior_batches),
 active_rank AS (
  SELECT *, ROW_NUMBER() OVER(ORDER BY active DESC,cached DESC,code) AS rank
  FROM distinct_batches WHERE duplicate_rank=1)
 INSERT marking.batches(product_ekn,product_code,batch_number,batch_date,recorded_utc,confirmation,is_active)
 SELECT ekn,code,number,date,cached,CASE WHEN ISJSON(confirmation)=1 THEN JSON_MODIFY(confirmation,'$.productEkn',ekn) END,
  CASE WHEN active=1 AND rank=1 AND ISJSON(confirmation)=1 THEN 1 ELSE 0 END
 FROM active_rank;
 UPDATE dbo.LabelData SET ProductEKN=NULLIF(LTRIM(RTRIM(ProductEKN)),N'')
 WHERE ProductEKN IS NOT NULL AND DATALENGTH(ProductEKN)<>DATALENGTH(LTRIM(RTRIM(ProductEKN)));
 UPDATE dbo.LabelData SET local_fields=JSON_MODIFY(JSON_MODIFY(local_fields,'$.__packlabelling_batch',NULL),'$.__packlabelling_active',NULL)
 WHERE JSON_VALUE(local_fields,'$.__packlabelling_batch') IS NOT NULL OR JSON_VALUE(local_fields,'$.__packlabelling_active') IS NOT NULL;
END;
IF COL_LENGTH(N'dbo.LabelData',N'BatchNumber') IS NOT NULL ALTER TABLE dbo.LabelData DROP COLUMN BatchNumber;
IF COL_LENGTH(N'dbo.LabelData',N'BatchDate') IS NOT NULL ALTER TABLE dbo.LabelData DROP COLUMN BatchDate;
-- EKN is the catalog key. Rows with no EKN are kept so an operator can supply one.
IF NOT EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.LabelData') AND name=N'ux_labeldata_ekn')
BEGIN
 UPDATE dbo.LabelData SET ProductEKN=NULLIF(LTRIM(RTRIM(ProductEKN)),N'')
 WHERE ProductEKN IS NOT NULL AND (LEN(ProductEKN)=0 OR DATALENGTH(ProductEKN)<>DATALENGTH(LTRIM(RTRIM(ProductEKN))));
 IF EXISTS(SELECT ProductEKN COLLATE Latin1_General_100_BIN2 FROM dbo.LabelData WHERE ProductEKN IS NOT NULL
  GROUP BY ProductEKN COLLATE Latin1_General_100_BIN2 HAVING COUNT_BIG(*)>1)
  THROW 51009,N'В dbo.LabelData есть повторяющиеся EKN. Укажите уникальные EKN перед обновлением. Обновление отменено.',1;
 IF EXISTS(SELECT 1 FROM sys.indexes WHERE object_id=OBJECT_ID(N'dbo.LabelData') AND name=N'ix_labeldata_ekn')
  DROP INDEX ix_labeldata_ekn ON dbo.LabelData;
 DECLARE @old_article_pk sysname=(SELECT name FROM sys.key_constraints WHERE parent_object_id=OBJECT_ID(N'dbo.LabelData') AND type=N'PK');
 IF @old_article_pk IS NOT NULL
 BEGIN
  DECLARE @drop_article_pk nvarchar(256)=N'ALTER TABLE dbo.LabelData DROP CONSTRAINT '+QUOTENAME(@old_article_pk);
  EXEC(@drop_article_pk);
 END;
 ALTER TABLE dbo.LabelData ALTER COLUMN ProductEKN nvarchar(8) COLLATE Latin1_General_100_BIN2 NULL;
 ALTER TABLE dbo.LabelData ALTER COLUMN ProductCode nvarchar(8) COLLATE Latin1_General_100_BIN2 NULL;
 ALTER TABLE dbo.LabelData ADD CONSTRAINT ck_labeldata_identity CHECK(
  (ProductEKN IS NOT NULL AND LEN(ProductEKN)>0) OR (ProductEKN IS NULL AND ProductCode IS NOT NULL));
 CREATE UNIQUE INDEX ux_labeldata_ekn ON dbo.LabelData(ProductEKN) WHERE ProductEKN IS NOT NULL;
 CREATE UNIQUE INDEX ux_labeldata_legacy ON dbo.LabelData(ProductCode) WHERE ProductEKN IS NULL;
 -- Old confirmation proofs used ProductCode. Require confirmation by EKN after upgrade.
 UPDATE marking.batches SET is_active=0 WHERE is_active=1 AND (
  product_ekn IS NULL OR ISNULL(JSON_VALUE(confirmation,'$.product.code'),N'') COLLATE Latin1_General_100_BIN2<>product_ekn);
END;
-- Widen published six-character catalog and batch keys without changing existing values.
IF COL_LENGTH(N'dbo.LabelData',N'ProductEKN')=12
BEGIN
 DROP INDEX ux_labeldata_ekn ON dbo.LabelData;
 DROP INDEX ux_labeldata_legacy ON dbo.LabelData;
 ALTER TABLE dbo.LabelData ALTER COLUMN ProductEKN nvarchar(8) COLLATE Latin1_General_100_BIN2 NULL;
 CREATE UNIQUE INDEX ux_labeldata_ekn ON dbo.LabelData(ProductEKN) WHERE ProductEKN IS NOT NULL;
 CREATE UNIQUE INDEX ux_labeldata_legacy ON dbo.LabelData(ProductCode) WHERE ProductEKN IS NULL;
END;
IF COL_LENGTH(N'marking.batches',N'product_ekn')=12
BEGIN
 DROP INDEX ux_batches_ekn ON marking.batches;
 DROP INDEX ux_batches_legacy ON marking.batches;
 ALTER TABLE marking.batches ALTER COLUMN product_ekn nvarchar(8) COLLATE Latin1_General_100_BIN2 NULL;
 CREATE UNIQUE INDEX ux_batches_ekn ON marking.batches(product_ekn,batch_date,batch_number) WHERE product_ekn IS NOT NULL;
 CREATE UNIQUE INDEX ux_batches_legacy ON marking.batches(product_code,batch_date,batch_number) WHERE product_ekn IS NULL;
END;
-- Reserve frozen QR codes before a job can be printed or replicated.
EXEC(N'CREATE OR ALTER FUNCTION marking.print_qr_owner(@id uniqueidentifier,@station nvarchar(64),@key nvarchar(200),@unit nvarchar(max))
RETURNS binary(32)
AS
BEGIN
 DECLARE @kind nvarchar(4000)=JSON_VALUE(@unit,N''$.kind'');
 IF @kind=N''Pallet''
 BEGIN
  DECLARE @number nvarchar(64)=JSON_VALUE(@unit,N''$.number''),
          @ekn nvarchar(64)=JSON_VALUE(@unit,N''$.product.code''),
          @batch nvarchar(64)=JSON_VALUE(@unit,N''$.product.batch''),
          @date nvarchar(10)=JSON_VALUE(@unit,N''$.product.batchDate'');
  RETURN HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),CONCAT(N''P:'',DATALENGTH(@station),N'':'',@station,
      N'':'',DATALENGTH(@number),N'':'',@number,N'':'',DATALENGTH(@ekn),N'':'',@ekn,
      N'':'',DATALENGTH(@batch),N'':'',@batch,N'':'',@date)));
 END;
 DECLARE @root nvarchar(32)=REPLACE(CONVERT(nvarchar(36),@id),N''-'',N'''');
 IF LEFT(@key,6)=N''retry/'' AND SUBSTRING(@key,39,1)=N''/'' AND TRY_CONVERT(binary(16),SUBSTRING(@key,7,32),2) IS NOT NULL
  SET @root=SUBSTRING(@key,7,32);
 RETURN HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),CONCAT(N''R:'',DATALENGTH(@station),N'':'',@station,N'':'',LOWER(@root))));
END');
IF OBJECT_ID(N'marking.print_qr_reservations',N'U') IS NULL
BEGIN
 CREATE TABLE marking.print_qr_reservations(qr_hash binary(32) NOT NULL PRIMARY KEY,owner_hash binary(32) NULL);
 -- A historical QR with several owners is retained and blocked for new work.
 EXEC(N';WITH history AS (
 SELECT CONVERT(binary(32),HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),q.qr))) AS qr_hash,
        CONVERT(char(64),marking.print_qr_owner(p.id,p.station_id,p.request_key,p.unit_json),2) AS owner_hex
 FROM marking.print_jobs p
 OUTER APPLY (SELECT [value] AS qr FROM OPENJSON(p.unit_json,N''$.labelFields'') WHERE [key]=N''УникКод'' AND [type]=1) label
 CROSS APPLY (SELECT COALESCE(NULLIF(p.qr_code,N'''') COLLATE Latin1_General_100_BIN2,label.qr) AS qr) q
 WHERE q.qr IS NOT NULL AND DATALENGTH(q.qr)>0
)
INSERT marking.print_qr_reservations(qr_hash,owner_hash)
SELECT qr_hash,CASE WHEN MIN(owner_hex)=MAX(owner_hex) THEN CONVERT(binary(32),MIN(owner_hex),2) END
FROM history GROUP BY qr_hash;');
END;
EXEC(N'CREATE OR ALTER PROCEDURE marking.reserve_print_qr @id uniqueidentifier,@station nvarchar(64),@key nvarchar(200),@unit nvarchar(max)
AS
BEGIN
 SET NOCOUNT ON;
 DECLARE @qr nvarchar(max);
 SELECT @qr=[value] FROM OPENJSON(@unit,N''$.labelFields'') WHERE [key]=N''УникКод'' AND [type]=1;
 IF @qr IS NULL OR DATALENGTH(@qr)=0 RETURN;
 IF DATALENGTH(@qr)>4096 THROW 51043,''QR code exceeds storage size.'',1;
 DECLARE @hash binary(32)=HASHBYTES(''SHA2_256'',CONVERT(varbinary(max),@qr)),
         @owner binary(32)=marking.print_qr_owner(@id,@station,@key,@unit);
 IF EXISTS(SELECT 1 FROM marking.print_qr_reservations WITH(UPDLOCK,HOLDLOCK) WHERE qr_hash=@hash)
 BEGIN
  IF NOT EXISTS(SELECT 1 FROM marking.print_qr_reservations WHERE qr_hash=@hash AND owner_hash=@owner)
   THROW 51042,''QR code already belongs to a different print job or historical records.'',1;
 END
 ELSE
  INSERT marking.print_qr_reservations(qr_hash,owner_hash) VALUES(@hash,@owner);
END');
IF DATABASE_PRINCIPAL_ID(N'packlabelling_runtime') IS NULL CREATE ROLE packlabelling_runtime AUTHORIZATION dbo;
GRANT SELECT,INSERT,UPDATE ON SCHEMA::marking TO packlabelling_runtime;
DENY DELETE ON SCHEMA::marking TO packlabelling_runtime;
GRANT SELECT,INSERT,UPDATE ON OBJECT::dbo.LabelData TO packlabelling_runtime;
DENY DELETE ON OBJECT::dbo.LabelData TO packlabelling_runtime;
DENY UPDATE,DELETE ON OBJECT::marking.print_artifacts TO packlabelling_runtime;
-- The runtime role can delete a single locked catalog row through the owner.
EXEC(N'CREATE OR ALTER PROCEDURE marking.delete_article @ekn nvarchar(8),@legacy nvarchar(8) AS
BEGIN
 SET NOCOUNT OFF;
 IF @ekn IS NOT NULL DELETE FROM dbo.LabelData WHERE ProductEKN=@ekn;
 ELSE DELETE FROM dbo.LabelData WHERE ProductEKN IS NULL AND ProductCode=@legacy;
END');
GRANT EXECUTE ON OBJECT::marking.delete_article TO packlabelling_runtime;
EXEC(N'CREATE OR ALTER PROCEDURE marking.delete_empty_batch @id bigint AS
BEGIN
 SET NOCOUNT ON;
 DELETE b
 OUTPUT deleted.is_active
 FROM marking.batches b
 WHERE b.id=@id AND NOT EXISTS(
   SELECT 1 FROM marking.print_jobs p WITH(HOLDLOCK)
   WHERE (p.stage=4 OR (p.stage IN(3,6) AND p.printed_utc IS NOT NULL))
     AND (b.batch_number IS NULL OR TRY_CONVERT(int,JSON_VALUE(p.unit_json,''$.product.batch''))=b.batch_number)
     AND (b.batch_date IS NULL OR TRY_CONVERT(date,JSON_VALUE(p.unit_json,''$.product.batchDate''),23)=b.batch_date)
     AND (
       LTRIM(RTRIM(JSON_VALUE(p.unit_json,''$.labelFields.ProductEKN''))) COLLATE Latin1_General_100_BIN2 IN
         (b.product_ekn,b.product_code,JSON_VALUE(b.confirmation,''$.product.code''))
       OR JSON_VALUE(p.unit_json,''$.product.code'') COLLATE Latin1_General_100_BIN2 IN
         (b.product_ekn,b.product_code,JSON_VALUE(b.confirmation,''$.product.code''))));
END');
GRANT EXECUTE ON OBJECT::marking.delete_empty_batch TO packlabelling_runtime;
GRANT EXECUTE ON OBJECT::marking.reserve_print_qr TO packlabelling_runtime;
DENY INSERT,UPDATE,DELETE ON OBJECT::marking.print_qr_reservations TO packlabelling_runtime;
-- Sequence NEXT VALUE FOR requires UPDATE; schema-level grant above covers it.
COMMIT;

