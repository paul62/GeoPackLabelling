-- SQL Server 2019. Optional migration for MXL fields on an existing installation.
-- No existing values are replaced. The local database already stores the complete UnitData JSON.
SET XACT_ABORT ON;
BEGIN TRAN;
IF OBJECT_ID(N'marking.Units',N'U') IS NULL THROW 51001,'Create marking.Units or adapt the existing data source first.',1;
IF COL_LENGTH(N'marking.Units',N'LabelFieldsJson') IS NULL
    EXEC(N'ALTER TABLE marking.Units ADD LabelFieldsJson nvarchar(max) NULL
        CONSTRAINT CK_MarkingUnits_LabelFieldsJson CHECK(LabelFieldsJson IS NULL OR ISJSON(LabelFieldsJson)=1)');
COMMIT;
