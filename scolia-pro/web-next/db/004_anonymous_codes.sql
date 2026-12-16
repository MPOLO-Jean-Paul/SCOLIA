BEGIN;
ALTER TABLE enrollments ADD COLUMN IF NOT EXISTS anonymous_code text CHECK(anonymous_code ~ '^[A-Z0-9][A-Z0-9-]{2,14}[A-Z0-9]$'), ADD COLUMN IF NOT EXISTS anonymous_assigned_at timestamptz;
CREATE UNIQUE INDEX IF NOT EXISTS enrollment_anonymous_code_unique ON enrollments(institution_id,year_id,anonymous_code) WHERE anonymous_code IS NOT NULL;
COMMIT;
