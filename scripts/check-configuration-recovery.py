from pathlib import Path

source=Path('src/PackLabelling.Infrastructure/LocalConfigurationRecovery.cs').read_text(encoding='utf-8-sig')
query=source.split('public const string ResetLoginSql="""\n',1)[1].split('\n""";',1)[0]
literal="N'"+query.replace("'","''")+"'"
sql=r'''
SET NOCOUNT ON;
CREATE DATABASE PackLabelling;
GO
USE PackLabelling;
GO
CREATE SCHEMA marking;
GO
CREATE TABLE marking.station_settings(id int PRIMARY KEY,station_id nvarchar(64),schema_version int);
INSERT marking.station_settings VALUES(1,N'recovery-check',1);
CREATE TABLE marking.history(id int PRIMARY KEY,payload nvarchar(100));
INSERT marking.history VALUES(17,N'keep this history');
CREATE SEQUENCE marking.job_sequence START WITH 700 INCREMENT BY 1;
CREATE LOGIN packlabelling_service WITH PASSWORD=N'Old_recovery_check_2026!',CHECK_POLICY=OFF,DEFAULT_DATABASE=PackLabelling;
CREATE USER packlabelling_service FOR LOGIN packlabelling_service;
CREATE ROLE packlabelling_runtime;
ALTER ROLE packlabelling_runtime ADD MEMBER packlabelling_service;
DECLARE @before varbinary(256)=(SELECT password_hash FROM sys.sql_logins WHERE name=N'packlabelling_service');
DECLARE @sid varbinary(85)=SUSER_SID(N'packlabelling_service');
DECLARE @script nvarchar(max)=__QUERY__;
BEGIN TRY
 EXEC sys.sp_executesql @script,N'@instance nvarchar(128),@station nvarchar(64),@password nvarchar(128)',N'',N'wrong-station',N'New_recovery_check_2026!';
 THROW 51001,'Wrong StationId was accepted.',1;
END TRY
BEGIN CATCH
 IF ERROR_NUMBER()<>51000 OR ERROR_MESSAGE() NOT LIKE N'StationId differs%' THROW;
END CATCH;
IF (SELECT password_hash FROM sys.sql_logins WHERE name=N'packlabelling_service')<>@before THROW 51001,'Station mismatch changed the password.',1;
PRINT 'PASS recovery: mismatched StationId rejected without changing password';
ALTER SERVER ROLE sysadmin ADD MEMBER packlabelling_service;
BEGIN TRY
 EXEC sys.sp_executesql @script,N'@instance nvarchar(128),@station nvarchar(64),@password nvarchar(128)',N'',N'recovery-check',N'New_recovery_check_2026!';
 THROW 51001,'Privileged application login was accepted.',1;
END TRY
BEGIN CATCH
 IF ERROR_NUMBER()<>51000 OR ERROR_MESSAGE() NOT LIKE N'Refusing to reset a privileged%' THROW;
END CATCH;
ALTER SERVER ROLE sysadmin DROP MEMBER packlabelling_service;
IF (SELECT password_hash FROM sys.sql_logins WHERE name=N'packlabelling_service')<>@before THROW 51001,'Privileged-login guard changed the password.',1;
PRINT 'PASS recovery: privileged login rejected without changing password';
EXEC sys.sp_executesql @script,N'@instance nvarchar(128),@station nvarchar(64),@password nvarchar(128)',N'',N'recovery-check',N'New_recovery_check_2026!';
IF PWDCOMPARE(N'New_recovery_check_2026!',(SELECT password_hash FROM sys.sql_logins WHERE name=N'packlabelling_service'))<>1 THROW 51001,'New password was not applied.',1;
IF SUSER_SID(N'packlabelling_service')<>@sid THROW 51001,'Login SID changed.',1;
IF (SELECT COUNT(*) FROM marking.history WHERE id=17 AND payload=N'keep this history')<>1 THROW 51001,'History changed.',1;
IF (SELECT CAST(current_value AS bigint) FROM sys.sequences WHERE object_id=OBJECT_ID(N'marking.job_sequence'))<>700 THROW 51001,'Job sequence changed.',1;
PRINT 'PASS recovery: password updated, login SID/history/job sequence preserved';
'''.replace('__QUERY__',literal)
Path('recovery-check.sql').write_text(sql,encoding='utf-8')
