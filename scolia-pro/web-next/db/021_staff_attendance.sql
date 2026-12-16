BEGIN;
CREATE TABLE staff_attendance_marks (
 institution_id uuid NOT NULL,staff_id uuid NOT NULL,day date NOT NULL,kind text NOT NULL CHECK(kind IN ('Entree','Sortie')),
 signed_at timestamptz NOT NULL,recorded_by uuid NOT NULL,
 PRIMARY KEY(institution_id,staff_id,day,kind),
 FOREIGN KEY(institution_id,staff_id) REFERENCES staff_members(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id),
 CHECK(day=(signed_at AT TIME ZONE 'Africa/Lubumbashi')::date)
);
CREATE TABLE staff_day_justifications (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,staff_id uuid NOT NULL,day date NOT NULL,
 reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 5 AND 2000),recorded_by uuid NOT NULL,recorded_at timestamptz NOT NULL DEFAULT now(),
 cancelled_at timestamptz,cancelled_by uuid,cancel_reason text,
 FOREIGN KEY(institution_id,staff_id) REFERENCES staff_members(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id),
 FOREIGN KEY(institution_id,cancelled_by) REFERENCES accounts(institution_id,id),
 CHECK(cancelled_at IS NULL OR (cancelled_by IS NOT NULL AND cancel_reason IS NOT NULL AND length(trim(cancel_reason)) BETWEEN 5 AND 2000))
);
CREATE UNIQUE INDEX staff_justification_active ON staff_day_justifications(institution_id,staff_id,day) WHERE cancelled_at IS NULL;
COMMIT;
