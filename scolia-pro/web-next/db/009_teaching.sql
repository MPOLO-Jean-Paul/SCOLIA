BEGIN;
CREATE TABLE IF NOT EXISTS staff_members (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 nom text NOT NULL, postnom text NOT NULL, prenom text NOT NULL, gender text NOT NULL CHECK(gender IN ('F','M')),
 function text NOT NULL, phone text CHECK(phone ~ '^[0-9]{10}$'), hire_date date NOT NULL, exit_date date CHECK(exit_date>=hire_date),
 active boolean NOT NULL DEFAULT true, account_id uuid,
 UNIQUE(institution_id,id), UNIQUE(institution_id,account_id), FOREIGN KEY(institution_id,account_id) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS teaching_periods (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL,
 code text NOT NULL CHECK(code IN ('S1','S2','JURY')), name text NOT NULL,
 start_date date NOT NULL, end_date date NOT NULL CHECK(end_date>=start_date),
 UNIQUE(institution_id,year_id,code), UNIQUE(institution_id,year_id,id),
 FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id)
);
CREATE TABLE IF NOT EXISTS courses (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL, promotion_id uuid NOT NULL,
 number int NOT NULL CHECK(number BETWEEN 1 AND 9999), name text NOT NULL, semester text NOT NULL CHECK(semester IN ('S1','S2','Annuel')),
 hours numeric(10,2) NOT NULL CHECK(hours>0), coefficient numeric(5,2) NOT NULL CHECK(coefficient>0 AND coefficient<=100),
 max_score numeric(6,2) NOT NULL CHECK(max_score BETWEEN 1 AND 2000), active boolean NOT NULL DEFAULT true,
 UNIQUE(institution_id,year_id,promotion_id,number), UNIQUE(institution_id,id),
 FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id)
);
CREATE UNIQUE INDEX IF NOT EXISTS course_unique_name ON courses(institution_id,year_id,promotion_id,lower(name)) WHERE active;
CREATE TABLE IF NOT EXISTS course_assignments (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, course_id uuid NOT NULL, staff_id uuid NOT NULL,
 started_on date NOT NULL, ended_on date CHECK(ended_on>=started_on), end_reason text, assigned_by uuid NOT NULL,
 FOREIGN KEY(institution_id,course_id) REFERENCES courses(institution_id,id),
 FOREIGN KEY(institution_id,staff_id) REFERENCES staff_members(institution_id,id),
 FOREIGN KEY(institution_id,assigned_by) REFERENCES accounts(institution_id,id)
);
CREATE UNIQUE INDEX IF NOT EXISTS course_one_teacher ON course_assignments(institution_id,course_id) WHERE ended_on IS NULL;
CREATE INDEX IF NOT EXISTS teacher_course_idx ON course_assignments(institution_id,staff_id) WHERE ended_on IS NULL;
COMMIT;
