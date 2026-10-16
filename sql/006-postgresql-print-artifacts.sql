-- PostgreSQL: apply before running the MXL preview build on an existing database.
-- Keep the archive with the local database backup. No jobs or sequence are reset.
BEGIN;
CREATE TABLE IF NOT EXISTS marking.print_artifacts(
    job_id uuid PRIMARY KEY REFERENCES marking.print_jobs(id),
    metadata jsonb NOT NULL CHECK(octet_length(metadata::text)<=1048576),
    prn bytea NOT NULL CHECK(octet_length(prn) BETWEEN 1 AND 16777216),
    png bytea NULL CHECK(png IS NULL OR octet_length(png) BETWEEN 24 AND 4194304));
COMMIT;
