BEGIN;
CREATE TABLE IF NOT EXISTS sponsorships (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, enrollment_id uuid NOT NULL,
 mode text NOT NULL CHECK(mode IN ('Complete','PartielleMensuelle')), sponsor_name text NOT NULL CHECK(length(trim(sponsor_name))>0),
 reason text NOT NULL CHECK(length(trim(reason))>0), effective_from date NOT NULL, active boolean NOT NULL DEFAULT true,
 created_by uuid NOT NULL, created_at timestamptz NOT NULL DEFAULT clock_timestamp(), ended_by uuid, ended_at timestamptz, end_reason text,
 UNIQUE(institution_id,id), FOREIGN KEY(institution_id,enrollment_id) REFERENCES enrollments(institution_id,id),
 FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id), FOREIGN KEY(institution_id,ended_by) REFERENCES accounts(institution_id,id)
);
CREATE INDEX IF NOT EXISTS sponsorship_active_idx ON sponsorships(institution_id,enrollment_id) WHERE active;
CREATE TABLE IF NOT EXISTS sponsorship_lines (
 institution_id uuid NOT NULL,sponsorship_id uuid NOT NULL,period_id uuid NOT NULL,amount numeric(16,2) NOT NULL CHECK(amount>0),
 PRIMARY KEY(sponsorship_id,period_id), FOREIGN KEY(institution_id,sponsorship_id) REFERENCES sponsorships(institution_id,id),
 FOREIGN KEY(period_id) REFERENCES billing_periods(id)
);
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
 ), coverage AS (
 SELECT s.institution_id,s.enrollment_id,bool_or(s.mode='Complete') AS complete FROM sponsorships s WHERE s.active GROUP BY s.institution_id,s.enrollment_id
 ), partial AS (
 SELECT s.institution_id,s.enrollment_id,l.period_id,sum(l.amount) AS total FROM sponsorships s JOIN sponsorship_lines l ON l.institution_id=s.institution_id AND l.sponsorship_id=s.id WHERE s.active AND s.mode='PartielleMensuelle' GROUP BY s.institution_id,s.enrollment_id,l.period_id
 ), calculated AS (
 SELECT d.*,coalesce(p.total,0)::numeric(16,2) AS paid,
 least(greatest(d.amount-coalesce(p.total,0),0),CASE WHEN coalesce(c.complete,false) THEN d.amount WHEN d.fee_kind='Mensualite' THEN coalesce(m.total,0) ELSE 0 END)::numeric(16,2) AS covered,
 coalesce(c.complete,false) AS fully_sponsored
 FROM dues d LEFT JOIN paid p ON p.institution_id=d.institution_id AND p.enrollment_id=d.enrollment_id AND p.fee_kind=d.fee_kind AND p.fee_id=d.fee_id
 LEFT JOIN coverage c ON c.institution_id=d.institution_id AND c.enrollment_id=d.enrollment_id
 LEFT JOIN partial m ON m.institution_id=d.institution_id AND m.enrollment_id=d.enrollment_id AND m.period_id=d.fee_id
 )
 SELECT institution_id,enrollment_id,fee_kind,fee_id,label,due_date,amount,paid,greatest(amount-paid-covered,0)::numeric(16,2) AS remaining,covered,(amount-covered)::numeric(16,2) AS net,fully_sponsored FROM calculated;
COMMIT;
