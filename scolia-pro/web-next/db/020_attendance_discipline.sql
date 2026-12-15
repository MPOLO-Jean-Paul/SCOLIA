BEGIN;
CREATE TABLE attendance_days (
 institution_id uuid NOT NULL,year_id uuid NOT NULL,promotion_id uuid NOT NULL,day date NOT NULL,confirmed_by uuid NOT NULL,
 PRIMARY KEY(institution_id,promotion_id,day),FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id),
 FOREIGN KEY(institution_id,confirmed_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE attendance_marks (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,day date NOT NULL,enrollment_id uuid NOT NULL,
 status text NOT NULL CHECK(status IN ('Present','Retard','Absent','Justifie')),reason text,
 recorded_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(institution_id,promotion_id,day,enrollment_id),
 FOREIGN KEY(institution_id,promotion_id,day) REFERENCES attendance_days(institution_id,promotion_id,day),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id),
 CHECK(status<>'Justifie' OR (reason IS NOT NULL AND length(trim(reason)) BETWEEN 5 AND 2000))
);
CREATE TABLE discipline_decisions (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,enrollment_id uuid NOT NULL,
 measure text NOT NULL CHECK(measure IN ('RenvoiTemporaire','RenvoiDefinitif','Convocation')),reason text NOT NULL CHECK(length(trim(reason)) BETWEEN 5 AND 2000),
 decision_date date NOT NULL,first_day date,last_day date,appointment_at timestamp,automatic boolean NOT NULL DEFAULT false,
 parent_name text,parent_phone text,recorded_by uuid NOT NULL,recorded_at timestamptz NOT NULL DEFAULT now(),
 cancelled_at timestamptz,cancelled_by uuid,cancel_reason text,
 reception text CHECK(reception IN ('Recu','Absent')),reception_note text,reception_at timestamptz,reception_by uuid,
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,cancelled_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,reception_by) REFERENCES accounts(institution_id,id),
 CHECK((measure='RenvoiTemporaire' AND first_day IS NOT NULL AND last_day>=first_day AND appointment_at IS NULL) OR (measure='RenvoiDefinitif' AND first_day IS NULL AND last_day IS NULL AND appointment_at IS NULL) OR (measure='Convocation' AND first_day IS NULL AND last_day IS NULL AND appointment_at IS NOT NULL)),
 CHECK(cancelled_at IS NULL OR (cancelled_by IS NOT NULL AND cancel_reason IS NOT NULL))
);
CREATE INDEX discipline_enrollment_idx ON discipline_decisions(institution_id,enrollment_id,decision_date);
CREATE VIEW learner_attendance_status AS
 SELECT d.institution_id,d.promotion_id,d.day,e.id AS enrollment_id,
 CASE WHEN EXISTS(SELECT 1 FROM discipline_decisions s WHERE s.institution_id=e.institution_id AND s.enrollment_id=e.id AND s.cancelled_at IS NULL AND ((s.measure='RenvoiDefinitif' AND s.decision_date<=d.day) OR (s.measure='RenvoiTemporaire' AND d.day BETWEEN s.first_day AND s.last_day))) THEN 'Exclu'
 WHEN m.status IS NOT NULL THEN m.status WHEN d.day<(now() AT TIME ZONE 'Africa/Lubumbashi')::date THEN 'NonSigne' ELSE 'EnAttente' END AS status,
 m.status AS recorded_status,m.reason
 FROM attendance_days d JOIN enrollments e ON e.institution_id=d.institution_id AND e.promotion_id=d.promotion_id AND e.enrolled_on<=d.day AND e.status='Actif'
 LEFT JOIN attendance_marks m ON m.institution_id=d.institution_id AND m.promotion_id=d.promotion_id AND m.day=d.day AND m.enrollment_id=e.id;
COMMIT;
