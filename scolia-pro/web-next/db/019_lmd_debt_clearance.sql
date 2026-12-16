BEGIN;
ALTER TABLE lmd_debts ADD CONSTRAINT lmd_debts_institution_id_id_key UNIQUE(institution_id,id);
CREATE TABLE lmd_debt_attempts (
 institution_id uuid NOT NULL,debt_id uuid NOT NULL,attempt int NOT NULL CHECK(attempt>0),current_enrollment_id uuid NOT NULL,
 mark numeric(4,2) NOT NULL CHECK(mark BETWEEN 0 AND 20),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 5 AND 300),
 jury_reference text NOT NULL CHECK(length(trim(jury_reference)) BETWEEN 1 AND 120),
 recorded_by uuid NOT NULL,recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,debt_id,attempt),
 FOREIGN KEY(institution_id,debt_id) REFERENCES lmd_debts(institution_id,id),
 FOREIGN KEY(institution_id,current_enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
CREATE UNIQUE INDEX lmd_debt_one_success ON lmd_debt_attempts(institution_id,debt_id) WHERE mark>=10;
CREATE VIEW lmd_debt_status AS
 SELECT d.*,e.learner_id,y.label AS origin_year,
 a.mark AS cleared_mark,a.recorded_at AS cleared_at,a.jury_reference AS clearance_reference,
 (SELECT count(*)::int FROM lmd_debt_attempts t WHERE t.institution_id=d.institution_id AND t.debt_id=d.id) AS attempt_count
 FROM lmd_debts d JOIN enrollments e ON e.institution_id=d.institution_id AND e.id=d.enrollment_id
 JOIN academic_years y ON y.institution_id=e.institution_id AND y.id=e.year_id
 LEFT JOIN lmd_debt_attempts a ON a.institution_id=d.institution_id AND a.debt_id=d.id AND a.mark>=10;
COMMIT;
