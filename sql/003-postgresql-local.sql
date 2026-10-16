-- PostgreSQL 16+. Run once in the local application database, as its schema owner.
-- PostgreSQL must use persistent storage, fsync=on and full_page_writes=on.
BEGIN;
CREATE SCHEMA IF NOT EXISTS marking;
CREATE TABLE IF NOT EXISTS marking.station_settings(
    id integer PRIMARY KEY CHECK(id=1),station_id varchar(64) NOT NULL,schema_version integer NOT NULL);
CREATE TABLE IF NOT EXISTS marking.product_cache(
    code varchar(64) PRIMARY KEY,payload jsonb NOT NULL,cached_utc timestamptz NOT NULL);
CREATE TABLE IF NOT EXISTS marking.unit_cache(
    kind integer NOT NULL CHECK(kind IN(0,1)),unit_number varchar(64) NOT NULL,
    payload jsonb NOT NULL,cached_utc timestamptz NOT NULL,PRIMARY KEY(kind,unit_number));
CREATE TABLE IF NOT EXISTS marking.requests(
    request_key varchar(200) PRIMARY KEY,stage integer NOT NULL CHECK(stage BETWEEN 0 AND 4),updated_utc timestamptz NOT NULL);
CREATE SEQUENCE IF NOT EXISTS marking.job_sequence AS bigint START WITH 1 INCREMENT BY 1
    MINVALUE 1 MAXVALUE 4294967295 NO CYCLE;
CREATE TABLE IF NOT EXISTS marking.print_jobs(
    id uuid PRIMARY KEY,station_id varchar(64) NOT NULL,request_key varchar(200) NOT NULL,
    marker integer NOT NULL CHECK(marker BETWEEN 0 AND 2),unit_json jsonb NOT NULL,
    job_sequence bigint NOT NULL UNIQUE CHECK(job_sequence BETWEEN 1 AND 4294967295),
    stage integer NOT NULL CHECK(stage BETWEEN 0 AND 6),
    revision bigint NOT NULL DEFAULT(1) CHECK(revision>0),synced_revision bigint NOT NULL DEFAULT(0),
    created_utc timestamptz NOT NULL,updated_utc timestamptz NOT NULL,
    sent_utc timestamptz NULL,printed_utc timestamptz NULL,applied_utc timestamptz NULL,error varchar(2000) NULL,
    UNIQUE(request_key,marker),CHECK(synced_revision>=0 AND synced_revision<=revision));
CREATE INDEX IF NOT EXISTS ix_print_jobs_pending ON marking.print_jobs(updated_utc,id) WHERE synced_revision<revision;
CREATE INDEX IF NOT EXISTS ix_print_jobs_history ON marking.print_jobs(created_utc DESC);
COMMIT;
-- Before switching an existing PLC from S7, set job_sequence above its previous numbers;
-- see docs/database-offline-sync.md. Do not reset this sequence in normal operation.

-- PostgreSQL: apply before running the MXL preview build on an existing database.
-- Keep the archive with the local database backup. No jobs or sequence are reset.
BEGIN;
CREATE TABLE IF NOT EXISTS marking.print_artifacts(
    job_id uuid PRIMARY KEY REFERENCES marking.print_jobs(id),
    metadata jsonb NOT NULL CHECK(octet_length(metadata::text)<=1048576),
    prn bytea NOT NULL CHECK(octet_length(prn) BETWEEN 1 AND 16777216),
    png bytea NULL CHECK(png IS NULL OR octet_length(png) BETWEEN 24 AND 4194304));
COMMIT;

-- PostgreSQL local article catalogue. ERP fields retain their names and NULL values.
BEGIN;
CREATE TABLE IF NOT EXISTS marking.articles(
    "LabelTemplate" varchar(100) NULL,
    "BatchNumber" integer NULL,
    "BatchDate" date NULL,
    "QREnabled" integer NULL,
    "QRSiteAddress" varchar(15) NULL,
    "QRManufacturer" varchar(2) NULL,
    "EANCodeSingle" varchar(13) NULL,
    "EANCodeGroup" varchar(13) NULL,
    "SinglePackQuantity" integer NULL,
    "GroupPackQuantity" integer NULL,
    "ProductCode" varchar(8) PRIMARY KEY CHECK(length(btrim("ProductCode")) BETWEEN 1 AND 8),
    "ProductEKN" varchar(6) NULL,
    "ProductCategory" varchar(100) NULL,
    "ProductMark" varchar(100) NULL,
    "ProductType" varchar(100) NULL,
    "Standart" varchar(100) NULL,
    "StandartNotify" varchar(100) NULL,
    "RollDimensions" varchar(20) NULL,
    "ProductMaterial" varchar(250) NULL,
    "Mass1sqm" varchar(5) NULL,
    "PalletNotify" varchar(250) NULL,
    "ProductCategoryEN" varchar(100) NULL,
    "ProductMarkEN" varchar(100) NULL,
    "ProductTypeEN" varchar(50) NULL,
    "StandartEN" varchar(100) NULL,
    "StandartNotifyEN" varchar(100) NULL,
    "ProductMaterialEN" varchar(250) NULL,
    "PalletNotifyEN" varchar(250) NULL,
    "ExpDate" varchar(15) NULL,
    "ExpDateEN" varchar(150) NULL,
    cached_utc timestamptz NOT NULL,
    local_fields jsonb NOT NULL DEFAULT '{}'::jsonb CHECK(jsonb_typeof(local_fields)='object'));
COMMIT;
