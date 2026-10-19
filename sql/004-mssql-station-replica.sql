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
COMMIT;
