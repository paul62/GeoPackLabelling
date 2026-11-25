-- MS SQL Server 2019. New replication table; existing PrintJobs is not changed.
SET XACT_ABORT ON;
BEGIN TRAN;
IF SCHEMA_ID(N'marking') IS NULL EXEC(N'CREATE SCHEMA marking');
IF OBJECT_ID(N'marking.StationPrintJobs',N'U') IS NULL
CREATE TABLE marking.StationPrintJobs(
    Id uniqueidentifier NOT NULL PRIMARY KEY,
    StationId nvarchar(64) COLLATE Latin1_General_100_BIN2 NOT NULL,
    RequestKey nvarchar(200) COLLATE Latin1_General_100_BIN2 NOT NULL,
    Marker int NOT NULL CHECK(Marker BETWEEN 0 AND 2),
    UnitJson nvarchar(max) COLLATE Latin1_General_100_BIN2 NOT NULL CHECK(ISJSON(UnitJson)=1),
    JobSequence bigint NOT NULL CHECK(JobSequence BETWEEN 1 AND 4294967295),
    Stage int NOT NULL CHECK(Stage BETWEEN 0 AND 6),SourceRevision bigint NOT NULL CHECK(SourceRevision>0),
    CreatedUtc datetime2(3) NOT NULL,UpdatedUtc datetime2(3) NOT NULL,
    SentUtc datetime2(3) NULL,PrintedUtc datetime2(3) NULL,AppliedUtc datetime2(3) NULL,
    Error nvarchar(2000) NULL,QrCode nvarchar(2048) NULL,ManualApplied bit NOT NULL DEFAULT(0),ReplicatedUtc datetime2(3) NOT NULL,
    CONSTRAINT UQ_MarkingStationPrintJobs_Sequence UNIQUE(StationId,JobSequence),
    CONSTRAINT UQ_MarkingStationPrintJobs_RequestMarker UNIQUE(StationId,RequestKey,Marker));
IF COL_LENGTH(N'marking.StationPrintJobs',N'QrCode') IS NULL
 ALTER TABLE marking.StationPrintJobs ADD QrCode nvarchar(2048) NULL;
IF COL_LENGTH(N'marking.StationPrintJobs',N'ManualApplied') IS NULL
 ALTER TABLE marking.StationPrintJobs ADD ManualApplied bit NOT NULL DEFAULT(0);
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
        CONVERT(char(64),marking.print_qr_owner(p.Id,p.StationId,p.RequestKey,p.UnitJson),2) AS owner_hex
 FROM marking.StationPrintJobs p
 OUTER APPLY (SELECT [value] AS qr FROM OPENJSON(p.UnitJson,N''$.labelFields'') WHERE [key]=N''УникКод'' AND [type]=1) label
 CROSS APPLY (SELECT COALESCE(NULLIF(p.QrCode,N'''') COLLATE Latin1_General_100_BIN2,label.qr) AS qr) q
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
COMMIT;
