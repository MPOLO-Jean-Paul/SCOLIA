BEGIN;
CREATE TABLE lmd_sessions (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,status text NOT NULL CHECK(status IN ('S1Publie','DeuxiemeSession','Cloturee')),
 s1_results jsonb,first_results jsonb,final_results jsonb,
 s1_by uuid,s1_at timestamptz,first_by uuid,first_at timestamptz,final_by uuid,final_at timestamptz,
 PRIMARY KEY(institution_id,promotion_id),FOREIGN KEY(institution_id,promotion_id) REFERENCES lmd_programs(institution_id,promotion_id),
 FOREIGN KEY(institution_id,s1_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,first_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,final_by) REFERENCES accounts(institution_id,id),
 CHECK(status<>'S1Publie' OR s1_results IS NOT NULL),CHECK(status='S1Publie' OR first_results IS NOT NULL),CHECK(status<>'Cloturee' OR final_results IS NOT NULL)
);
CREATE TABLE lmd_debts (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,promotion_id uuid NOT NULL,enrollment_id uuid NOT NULL,unit_id uuid NOT NULL,
 credits numeric(4,2) NOT NULL CHECK(credits>0 AND credits<=30),unit_code text NOT NULL,unit_name text NOT NULL,semester text NOT NULL CHECK(semester IN ('S1','S2')),created_at timestamptz NOT NULL DEFAULT now(),
 UNIQUE(institution_id,promotion_id,enrollment_id,unit_id),FOREIGN KEY(institution_id,promotion_id) REFERENCES lmd_sessions(institution_id,promotion_id),
 FOREIGN KEY(institution_id,promotion_id,unit_id) REFERENCES lmd_units(institution_id,promotion_id,id),FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id)
);
CREATE INDEX lmd_debts_enrollment_idx ON lmd_debts(institution_id,enrollment_id);
COMMIT;
