BEGIN;
CREATE TABLE epst_sessions (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,status text NOT NULL CHECK(status IN ('Repechage','Cloturee')),
 max_repechage int NOT NULL CHECK(max_repechage BETWEEN 0 AND 5),first_results jsonb NOT NULL,final_results jsonb,
 closed_by uuid NOT NULL,first_closed_at timestamptz NOT NULL DEFAULT now(),final_closed_at timestamptz,final_closed_by uuid,
 PRIMARY KEY(institution_id,promotion_id),FOREIGN KEY(institution_id,promotion_id) REFERENCES epst_class_rules(institution_id,promotion_id),
 FOREIGN KEY(institution_id,closed_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,final_closed_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE epst_repechage_marks (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,enrollment_id uuid NOT NULL,subject_id uuid NOT NULL,
 score numeric(6,2) NOT NULL CHECK(score>=0),max_score numeric(6,2) NOT NULL CHECK(max_score>0 AND max_score<=1000 AND score<=max_score),recorded_by uuid NOT NULL,
 PRIMARY KEY(institution_id,promotion_id,enrollment_id,subject_id),
 FOREIGN KEY(institution_id,promotion_id) REFERENCES epst_sessions(institution_id,promotion_id),
 FOREIGN KEY(institution_id,promotion_id,subject_id) REFERENCES epst_subjects(institution_id,promotion_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
