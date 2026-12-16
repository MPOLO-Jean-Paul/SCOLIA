BEGIN;
ALTER TABLE learners ADD COLUMN IF NOT EXISTS gender text CHECK(gender IN ('F','M')), ADD COLUMN IF NOT EXISTS birth_date date, ADD COLUMN IF NOT EXISTS birth_place text, ADD COLUMN IF NOT EXISTS address text, ADD COLUMN IF NOT EXISTS guardian_name text, ADD COLUMN IF NOT EXISTS guardian_phone text CHECK(guardian_phone ~ '^[0-9]{10}$'), ADD COLUMN IF NOT EXISTS guardian_phone2 text CHECK(guardian_phone2 ~ '^[0-9]{10}$'), ADD COLUMN IF NOT EXISTS version integer NOT NULL DEFAULT 1;
CREATE TABLE IF NOT EXISTS enrollments (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL,
 learner_id uuid NOT NULL, year_id uuid NOT NULL, promotion_id uuid NOT NULL,
 enrolled_on date NOT NULL, status text NOT NULL DEFAULT 'Actif' CHECK(status IN ('Actif','Suspendu','Sorti','Diplômé','Transféré')),
 is_reenrollment boolean NOT NULL DEFAULT false,
 FOREIGN KEY(institution_id,learner_id) REFERENCES learners(institution_id,id),
 FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id),
 UNIQUE(institution_id,learner_id,year_id)
);
CREATE UNIQUE INDEX IF NOT EXISTS promotion_year_identity ON promotions(institution_id,year_id,id);
DO $$ BEGIN
 IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='enrollments_promotion_year_fk' AND conrelid='enrollments'::regclass) THEN
 ALTER TABLE enrollments ADD CONSTRAINT enrollments_promotion_year_fk FOREIGN KEY(institution_id,year_id,promotion_id) REFERENCES promotions(institution_id,year_id,id);
 END IF;
END $$;
CREATE INDEX IF NOT EXISTS enrollments_promotion ON enrollments(institution_id,promotion_id,status);
CREATE INDEX IF NOT EXISTS learners_identity ON learners(institution_id,upper(nom),upper(postnom),upper(prenom));
COMMIT;
