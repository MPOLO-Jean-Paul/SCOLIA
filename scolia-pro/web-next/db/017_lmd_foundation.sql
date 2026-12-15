BEGIN;
CREATE TABLE lmd_programs (
 institution_id uuid NOT NULL,year_id uuid NOT NULL,promotion_id uuid NOT NULL,
 compensate_within boolean NOT NULL DEFAULT true,compensate_between boolean NOT NULL DEFAULT false,
 validated_by uuid,validated_at timestamptz,
 PRIMARY KEY(institution_id,promotion_id), FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id),
 FOREIGN KEY(institution_id,validated_by) REFERENCES accounts(institution_id,id), CHECK(NOT compensate_between OR compensate_within)
);
CREATE TABLE lmd_units (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,id uuid NOT NULL DEFAULT gen_random_uuid(),
 code text NOT NULL,name text NOT NULL,semester text NOT NULL CHECK(semester IN ('S1','S2')),credits numeric(4,2) NOT NULL CHECK(credits>0 AND credits<=30),
 PRIMARY KEY(institution_id,promotion_id,id),UNIQUE(institution_id,promotion_id,code),FOREIGN KEY(institution_id,promotion_id) REFERENCES lmd_programs(institution_id,promotion_id)
);
CREATE TABLE lmd_elements (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,id uuid NOT NULL DEFAULT gen_random_uuid(),unit_id uuid NOT NULL,
 code text NOT NULL,name text NOT NULL,weight numeric(8,2) NOT NULL CHECK(weight>0 AND weight<=10000),
 PRIMARY KEY(institution_id,promotion_id,id),UNIQUE(institution_id,promotion_id,code),FOREIGN KEY(institution_id,promotion_id,unit_id) REFERENCES lmd_units(institution_id,promotion_id,id)
);
CREATE TABLE lmd_marks (
 institution_id uuid NOT NULL,promotion_id uuid NOT NULL,enrollment_id uuid NOT NULL,element_id uuid NOT NULL,
 session int NOT NULL CHECK(session IN (1,2)),score numeric(4,2) NOT NULL CHECK(score BETWEEN 0 AND 20),
 recorded_by uuid NOT NULL,updated_at timestamptz NOT NULL DEFAULT now(),
 PRIMARY KEY(institution_id,promotion_id,enrollment_id,element_id,session),
 FOREIGN KEY(institution_id,promotion_id,element_id) REFERENCES lmd_elements(institution_id,promotion_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
