BEGIN;
ALTER TABLE expenses ADD CONSTRAINT expenses_institution_id_id_key UNIQUE(institution_id,id);
CREATE TABLE payroll_payments (
 institution_id uuid NOT NULL,slip_id uuid NOT NULL,expense_id uuid,
 paid_on date NOT NULL,amount numeric(16,2) NOT NULL CHECK(amount BETWEEN 0 AND 1000000000000),
 method text NOT NULL CHECK(method IN ('Especes','MobileMoney','Cheque','SansVersement')),reference text,
 recorded_by uuid NOT NULL,recorded_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,slip_id),UNIQUE(institution_id,expense_id),
 FOREIGN KEY(institution_id,slip_id) REFERENCES payroll_slips(institution_id,id),
 FOREIGN KEY(institution_id,expense_id) REFERENCES expenses(institution_id,id),
 FOREIGN KEY(institution_id,recorded_by) REFERENCES accounts(institution_id,id),
 CHECK((amount=0 AND expense_id IS NULL AND method='SansVersement') OR (amount>0 AND expense_id IS NOT NULL AND method<>'SansVersement')),
 CHECK(method NOT IN ('MobileMoney','Cheque') OR (reference IS NOT NULL AND length(trim(reference))>0))
);
COMMIT;
