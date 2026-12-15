BEGIN;
CREATE TABLE IF NOT EXISTS expense_counters (
 institution_id uuid NOT NULL REFERENCES institutions(id), calendar_year int NOT NULL, last_number bigint NOT NULL CHECK(last_number>0), PRIMARY KEY(institution_id,calendar_year)
);
CREATE TABLE IF NOT EXISTS expenses (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL,
 number text NOT NULL, expense_date date NOT NULL, category text NOT NULL, beneficiary text NOT NULL, description text NOT NULL,
 amount numeric(16,2) NOT NULL CHECK(amount>0), method text NOT NULL CHECK(method IN ('Especes','MobileMoney','Cheque')), reference text,
 status text NOT NULL DEFAULT 'Valide' CHECK(status IN ('Valide','Annule')), created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 idempotency_key uuid NOT NULL, request_hash text NOT NULL, cancelled_at timestamptz, cancelled_by uuid, cancellation_reason text,
 UNIQUE(institution_id,number), UNIQUE(institution_id,idempotency_key),
 FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id),
 FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id),
 FOREIGN KEY(institution_id,cancelled_by) REFERENCES accounts(institution_id,id)
);
CREATE INDEX IF NOT EXISTS expenses_date_idx ON expenses(institution_id,expense_date,status);
CREATE TABLE IF NOT EXISTS cash_closings (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 closing_date date NOT NULL, period_start date NOT NULL, opening numeric(18,2) NOT NULL,
 cash_in numeric(18,2) NOT NULL, cash_out numeric(18,2) NOT NULL, expected numeric(18,2) NOT NULL,
 counted numeric(18,2) NOT NULL CHECK(counted>=0), difference numeric(18,2) NOT NULL,
 note text, created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 UNIQUE(institution_id,closing_date), FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id),
 CHECK(expected=opening+cash_in-cash_out), CHECK(difference=counted-expected),
 CHECK(difference=0 OR length(trim(note))>0)
);
ALTER TABLE receipts ALTER COLUMN created_at SET DEFAULT clock_timestamp();
COMMIT;
