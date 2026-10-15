-- Optional sample data for a separate commissioning database.
SET XACT_ABORT ON;
BEGIN TRAN;
IF NOT EXISTS(SELECT 1 FROM marking.Products WHERE Code=N'100241')
INSERT marking.Products(Code,Name,Batch,BatchDate) VALUES(N'100241',N'Упаковочный материал',N'261010-01','20261010');
IF NOT EXISTS(SELECT 1 FROM marking.Units WHERE Kind=0 AND UnitNumber=N'034827')
INSERT marking.Units(Kind,UnitNumber,ProductCode,LengthMetres,RollCount) VALUES(0,N'034827',N'100241',850,0);
IF NOT EXISTS(SELECT 1 FROM marking.Units WHERE Kind=1 AND UnitNumber=N'001284')
INSERT marking.Units(Kind,UnitNumber,ProductCode,LengthMetres,RollCount) VALUES(1,N'001284',N'100241',0,24);
COMMIT;
