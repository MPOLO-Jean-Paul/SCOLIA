BEGIN;
CREATE TABLE IF NOT EXISTS deliberation_sessions (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL,promotion_id uuid NOT NULL,
 period text NOT NULL CHECK(period IN ('S1','S2','Annuel')), status text NOT NULL DEFAULT 'Ouverte' CHECK(status IN ('Ouverte','Cloturee')),
 revision int NOT NULL DEFAULT 0 CHECK(revision>=0), UNIQUE(institution_id,id), UNIQUE(institution_id,year_id,promotion_id,period),
 FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id)
);
CREATE TABLE IF NOT EXISTS deliberation_snapshots (
 institution_id uuid NOT NULL,session_id uuid NOT NULL,revision int NOT NULL CHECK(revision>0),
 results jsonb NOT NULL, president text NOT NULL, notes text, closed_by uuid NOT NULL,closed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 reopened_by uuid,reopened_at timestamptz,reopen_reason text,
 PRIMARY KEY(institution_id,session_id,revision), FOREIGN KEY(institution_id,session_id) REFERENCES deliberation_sessions(institution_id,id),
 FOREIGN KEY(institution_id,closed_by) REFERENCES accounts(institution_id,id), FOREIGN KEY(institution_id,reopened_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS jury_decisions (
 institution_id uuid NOT NULL,session_id uuid NOT NULL,enrollment_id uuid NOT NULL,
 outcome text NOT NULL CHECK(outcome IN ('Admis','Ajourné')),reason text NOT NULL CHECK(length(trim(reason))>=5),decided_by uuid NOT NULL,decided_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,session_id,enrollment_id),FOREIGN KEY(institution_id,session_id) REFERENCES deliberation_sessions(institution_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id), FOREIGN KEY(institution_id,decided_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
