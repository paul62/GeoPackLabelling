-- SQL Server 2019. Run in the chosen database; this script creates only schema marking.
SET XACT_ABORT ON;
BEGIN TRAN;
IF SCHEMA_ID(N'marking') IS NULL EXEC(N'CREATE SCHEMA marking');
IF OBJECT_ID(N'marking.Products',N'U') IS NULL
CREATE TABLE marking.Products(
    Code nvarchar(64) NOT NULL PRIMARY KEY, Name nvarchar(200) NOT NULL,
    Batch nvarchar(64) NOT NULL, BatchDate date NOT NULL);
IF OBJECT_ID(N'marking.Units',N'U') IS NULL
CREATE TABLE marking.Units(
    Kind int NOT NULL CHECK(Kind IN(0,1)), UnitNumber nvarchar(64) NOT NULL,
    ProductCode nvarchar(64) NOT NULL REFERENCES marking.Products(Code),
    LengthMetres decimal(18,3) NOT NULL DEFAULT(0), RollCount int NOT NULL DEFAULT(0),
    LabelFieldsJson nvarchar(max) NULL CHECK(LabelFieldsJson IS NULL OR ISJSON(LabelFieldsJson)=1),
    CONSTRAINT PK_MarkingUnits PRIMARY KEY(Kind,UnitNumber));
IF OBJECT_ID(N'marking.Requests',N'U') IS NULL
CREATE TABLE marking.Requests(
    RequestKey nvarchar(200) NOT NULL PRIMARY KEY, Stage int NOT NULL CHECK(Stage BETWEEN 0 AND 4),
    UpdatedUtc datetime2(3) NOT NULL);
IF OBJECT_ID(N'marking.JobSequence',N'SO') IS NULL
EXEC(N'CREATE SEQUENCE marking.JobSequence AS bigint START WITH 1 INCREMENT BY 1 MINVALUE 1 MAXVALUE 4294967295 NO CYCLE');
IF OBJECT_ID(N'marking.PrintJobs',N'U') IS NULL
CREATE TABLE marking.PrintJobs(
    Id uniqueidentifier NOT NULL PRIMARY KEY, RequestKey nvarchar(200) NOT NULL,
    Marker int NOT NULL CHECK(Marker BETWEEN 0 AND 2), UnitJson nvarchar(max) NOT NULL CHECK(ISJSON(UnitJson)=1),
    JobSequence bigint NOT NULL, Stage int NOT NULL CHECK(Stage BETWEEN 0 AND 6),
    CreatedUtc datetime2(3) NOT NULL, UpdatedUtc datetime2(3) NOT NULL,
    SentUtc datetime2(3) NULL, PrintedUtc datetime2(3) NULL, AppliedUtc datetime2(3) NULL,
    Error nvarchar(2000) NULL,
    CONSTRAINT UQ_MarkingPrintJobs_RequestMarker UNIQUE(RequestKey,Marker),
    CONSTRAINT UQ_MarkingPrintJobs_Sequence UNIQUE(JobSequence));
COMMIT;
