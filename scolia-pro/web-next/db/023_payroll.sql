BEGIN;
CREATE TABLE payroll_calendars (
 institution_id uuid NOT NULL REFERENCES institutions(id),month date NOT NULL CHECK(extract(day FROM month)=1),
 working_days int[] NOT NULL CHECK(cardinality(working_days) BETWEEN 1 AND 31),
 confirmed_by uuid NOT NULL,confirmed_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 PRIMARY KEY(institution_id,month),FOREIGN KEY(institution_id,confirmed_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE payroll_slips (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(),institution_id uuid NOT NULL,staff_id uuid NOT NULL,month date NOT NULL,
 currency_code text NOT NULL,currency_symbol text NOT NULL,
 base numeric(16,2) NOT NULL CHECK(base>0 AND base<=1000000000000),
 allowances numeric(16,2) NOT NULL CHECK(allowances BETWEEN 0 AND 1000000000000),
 deductions numeric(16,2) NOT NULL CHECK(deductions BETWEEN 0 AND 1000000000000),
 advances numeric(16,2) NOT NULL CHECK(advances BETWEEN 0 AND 1000000000000),
 net numeric(16,2) GENERATED ALWAYS AS (base+allowances-deductions-advances) STORED,
 adjustment_reason text, status text NOT NULL DEFAULT 'Brouillon' CHECK(status IN ('Brouillon','Valide')),
 version int NOT NULL DEFAULT 1,prepared_by uuid NOT NULL,prepared_at timestamptz NOT NULL DEFAULT clock_timestamp(),
 approved_by uuid,approved_at timestamptz,snapshot jsonb,
 UNIQUE(institution_id,staff_id,month),UNIQUE(institution_id,id),
 FOREIGN KEY(institution_id,month) REFERENCES payroll_calendars(institution_id,month),
 FOREIGN KEY(institution_id,staff_id) REFERENCES staff_members(institution_id,id),
 FOREIGN KEY(institution_id,prepared_by) REFERENCES accounts(institution_id,id),FOREIGN KEY(institution_id,approved_by) REFERENCES accounts(institution_id,id),
 CHECK(net BETWEEN 0 AND 1000000000000),CHECK((deductions=0 AND advances=0) OR (adjustment_reason IS NOT NULL AND length(trim(adjustment_reason))>=5)),
 CHECK(status<>'Valide' OR (approved_by IS NOT NULL AND approved_at IS NOT NULL AND snapshot IS NOT NULL))
);
CREATE INDEX payroll_month_idx ON payroll_slips(institution_id,month,status);
COMMIT;
