BEGIN;
ALTER TABLE learners
  ADD COLUMN nationality text,
  ADD COLUMN permanent_number text,
  ADD COLUMN phone text,
  ADD COLUMN email text,
  ADD COLUMN guardian_relation text,
  ADD COLUMN notes text;
ALTER TABLE enrollments
  ADD COLUMN exit_date date,
  ADD COLUMN exit_reason text;
ALTER TABLE receipts DROP CONSTRAINT receipts_method_check;
ALTER TABLE receipts ADD CONSTRAINT receipts_method_check
  CHECK (method IN ('Especes','MobileMoney','Cheque','Banque','Autre'));
COMMIT;
