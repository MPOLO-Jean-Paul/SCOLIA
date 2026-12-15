BEGIN;
ALTER TABLE institutions ADD COLUMN IF NOT EXISTS whole_amounts_only boolean NOT NULL DEFAULT true;
CREATE UNIQUE INDEX IF NOT EXISTS enrollment_identity_idx ON enrollments(institution_id,id);
CREATE TABLE IF NOT EXISTS receipt_counters (
 institution_id uuid NOT NULL REFERENCES institutions(id), calendar_year int NOT NULL, last_number bigint NOT NULL CHECK(last_number>0), PRIMARY KEY(institution_id,calendar_year)
);
CREATE TABLE IF NOT EXISTS receipts (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, enrollment_id uuid NOT NULL,
 number text NOT NULL, verification_code text NOT NULL UNIQUE, payment_date date NOT NULL,
 amount numeric(16,2) NOT NULL CHECK(amount>0), method text NOT NULL CHECK(method IN ('Especes','MobileMoney','Cheque')),
 reference text, status text NOT NULL DEFAULT 'Valide' CHECK(status IN ('Valide','Annule')), created_by uuid NOT NULL,
 idempotency_key uuid NOT NULL, request_hash text NOT NULL, snapshot jsonb NOT NULL, created_at timestamptz NOT NULL DEFAULT now(),
 UNIQUE(institution_id,number), UNIQUE(institution_id,idempotency_key), UNIQUE(institution_id,enrollment_id,id),
 FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS receipt_allocations (
 institution_id uuid NOT NULL, enrollment_id uuid NOT NULL, receipt_id uuid NOT NULL,
 fee_kind text NOT NULL CHECK(fee_kind IN ('Mensualite','Ponctuel')), fee_id uuid NOT NULL, amount numeric(16,2) NOT NULL CHECK(amount>0),
 PRIMARY KEY(receipt_id,fee_kind,fee_id),
 FOREIGN KEY(institution_id,enrollment_id,receipt_id) REFERENCES receipts(institution_id,enrollment_id,id)
);
CREATE INDEX IF NOT EXISTS allocation_fee_lookup ON receipt_allocations(institution_id,enrollment_id,fee_kind,fee_id);
CREATE OR REPLACE VIEW enrollment_fee_lines AS
 WITH dues AS (
  SELECT e.institution_id,e.id AS enrollment_id,'Mensualite'::text AS fee_kind,b.id AS fee_id,to_char(b.month_start,'YYYY-MM') AS label,b.due_date,p.monthly_fee AS amount
  FROM enrollments e JOIN promotions p ON p.institution_id=e.institution_id AND p.id=e.promotion_id
  JOIN billing_periods b ON b.institution_id=e.institution_id AND b.year_id=e.year_id
  UNION ALL
  SELECT e.institution_id,e.id,'Ponctuel'::text,f.id,f.label,f.due_date,f.amount
  FROM enrollments e JOIN promotion_fees f ON f.institution_id=e.institution_id AND f.promotion_id=e.promotion_id
 ), paid AS (
  SELECT a.institution_id,a.enrollment_id,a.fee_kind,a.fee_id,sum(a.amount) AS total
  FROM receipt_allocations a JOIN receipts r ON r.institution_id=a.institution_id AND r.enrollment_id=a.enrollment_id AND r.id=a.receipt_id
  WHERE r.status='Valide' GROUP BY a.institution_id,a.enrollment_id,a.fee_kind,a.fee_id
 )
 SELECT d.*,coalesce(p.total,0)::numeric(16,2) AS paid,greatest(d.amount-coalesce(p.total,0),0)::numeric(16,2) AS remaining
 FROM dues d LEFT JOIN paid p ON p.institution_id=d.institution_id AND p.enrollment_id=d.enrollment_id AND p.fee_kind=d.fee_kind AND p.fee_id=d.fee_id;
COMMIT;
