BEGIN;
CREATE TABLE epst_class_rules (
 institution_id uuid NOT NULL,year_id uuid NOT NULL,promotion_id uuid NOT NULL,
 cycle text NOT NULL CHECK(cycle IN ('Primaire','Secondaire','Maternelle')), terms int NOT NULL CHECK(terms BETWEEN 1 AND 3), work_periods int NOT NULL CHECK(work_periods BETWEEN 1 AND 3),
 exam_factor numeric(3,1) NOT NULL CHECK(exam_factor BETWEEN 1 AND 4), validated_by uuid NOT NULL, validated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(institution_id,promotion_id), FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id), FOREIGN KEY(institution_id,validated_by) REFERENCES accounts(institution_id,id),
 CHECK((cycle='Primaire' AND terms=3) OR (cycle='Secondaire' AND terms=2) OR (cycle='Maternelle' AND terms=3))
);
CREATE TABLE epst_periods (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL, id uuid NOT NULL DEFAULT gen_random_uuid(), ordinal int NOT NULL, term int NOT NULL, code text NOT NULL, is_exam boolean NOT NULL,
 PRIMARY KEY(institution_id,promotion_id,id), UNIQUE(institution_id,promotion_id,ordinal), UNIQUE(institution_id,promotion_id,code), FOREIGN KEY(institution_id,promotion_id) REFERENCES epst_class_rules(institution_id,promotion_id)
);
CREATE TABLE epst_subjects (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,id uuid NOT NULL DEFAULT gen_random_uuid(), code text NOT NULL,name text NOT NULL,period_max numeric(6,2) NOT NULL CHECK(period_max>0 AND period_max<=1000),
 PRIMARY KEY(institution_id,promotion_id,id), UNIQUE(institution_id,promotion_id,code), FOREIGN KEY(institution_id,promotion_id) REFERENCES epst_class_rules(institution_id,promotion_id)
);
CREATE TABLE epst_scores (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,enrollment_id uuid NOT NULL,subject_id uuid NOT NULL,period_id uuid NOT NULL,evaluation_code text NOT NULL,
 score numeric(6,2) NOT NULL CHECK(score>=0),max_score numeric(6,2) NOT NULL CHECK(max_score>0 AND max_score<=1000 AND score<=max_score), recorded_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(institution_id,promotion_id,enrollment_id,subject_id,period_id,evaluation_code),
 FOREIGN KEY(institution_id,promotion_id,subject_id) REFERENCES epst_subjects(institution_id,promotion_id,id),
 FOREIGN KEY(institution_id,promotion_id,period_id) REFERENCES epst_periods(institution_id,promotion_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE epst_observations (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,enrollment_id uuid NOT NULL,period_id uuid NOT NULL,observation text NOT NULL CHECK(length(trim(observation)) BETWEEN 1 AND 1000),recorded_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(institution_id,promotion_id,enrollment_id,period_id),FOREIGN KEY(institution_id,promotion_id,period_id) REFERENCES epst_periods(institution_id,promotion_id,id),FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
