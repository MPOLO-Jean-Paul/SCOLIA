BEGIN;
CREATE TABLE IF NOT EXISTS course_marks (
 institution_id uuid NOT NULL, course_id uuid NOT NULL, enrollment_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('S1','S2','Appui')), value numeric(6,2) NOT NULL CHECK(value>=0 AND value<=2000 AND (kind<>'Appui' OR value<=10)),
 recorded_by uuid NOT NULL, updated_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,course_id,enrollment_id,kind),
 FOREIGN KEY(institution_id,course_id) REFERENCES courses(institution_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS mark_submissions (
 institution_id uuid NOT NULL, course_id uuid NOT NULL, kind text NOT NULL CHECK(kind IN ('S1','S2','Appui')),
 submitted_by uuid NOT NULL, submitted_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,course_id,kind),
 FOREIGN KEY(institution_id,course_id) REFERENCES courses(institution_id,id),
 FOREIGN KEY(institution_id,submitted_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
