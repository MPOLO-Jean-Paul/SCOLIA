BEGIN;
CREATE TABLE exam_sessions (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,year_id uuid NOT NULL,title text NOT NULL CHECK(length(trim(title)) BETWEEN 3 AND 80),
 starts_on date NOT NULL,ends_on date NOT NULL CHECK(ends_on>=starts_on),created_by uuid NOT NULL,created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(institution_id,id),UNIQUE(institution_id,year_id,title),FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id),
 FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE exam_cards (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,session_id uuid NOT NULL,enrollment_id uuid NOT NULL,
 code text UNIQUE NOT NULL CHECK(code ~ '^[A-F0-9]{32}$'),snapshot jsonb NOT NULL,
 issued_by uuid NOT NULL,issued_at timestamptz NOT NULL DEFAULT clock_timestamp(),revoked_by uuid,revoked_at timestamptz,revoke_reason text,
 UNIQUE(institution_id,session_id,enrollment_id),FOREIGN KEY(institution_id,session_id) REFERENCES exam_sessions(institution_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),FOREIGN KEY(institution_id,issued_by) REFERENCES accounts(institution_id,id),
 FOREIGN KEY(institution_id,revoked_by) REFERENCES accounts(institution_id,id),
 CHECK(revoked_at IS NULL OR (revoked_by IS NOT NULL AND revoke_reason IS NOT NULL AND length(trim(revoke_reason))>=5))
);
COMMIT;
