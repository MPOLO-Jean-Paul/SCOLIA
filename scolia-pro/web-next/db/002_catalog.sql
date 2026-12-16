BEGIN;
ALTER TABLE institutions ADD COLUMN IF NOT EXISTS short_name text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS address text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS city text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS phone text NOT NULL DEFAULT '', ADD COLUMN IF NOT EXISTS currency_code text NOT NULL DEFAULT 'CDF' CHECK(currency_code ~ '^[A-Z]{3}$'), ADD COLUMN IF NOT EXISTS currency_symbol text NOT NULL DEFAULT 'FC';
CREATE TABLE IF NOT EXISTS academic_years (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 label text NOT NULL CHECK(label ~ '^[0-9]{4}-[0-9]{4}$'), start_date date NOT NULL, end_date date NOT NULL CHECK(end_date>=start_date),
 month_count int NOT NULL CHECK(month_count BETWEEN 1 AND 12), due_day int NOT NULL CHECK(due_day BETWEEN 1 AND 28),
 is_current boolean NOT NULL DEFAULT false, closed boolean NOT NULL DEFAULT false, CHECK(NOT (closed AND is_current)),
 UNIQUE(institution_id,label), UNIQUE(institution_id,id)
);
CREATE UNIQUE INDEX IF NOT EXISTS academic_one_current ON academic_years(institution_id) WHERE is_current;
CREATE TABLE IF NOT EXISTS billing_periods (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL,
 month_start date NOT NULL, due_date date NOT NULL CHECK(due_date>month_start),
 FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id),
 UNIQUE(institution_id,year_id,month_start)
);
CREATE TABLE IF NOT EXISTS sections (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 code text NOT NULL, name text NOT NULL, active boolean NOT NULL DEFAULT true,
 UNIQUE(institution_id,code), UNIQUE(institution_id,id)
);
CREATE TABLE IF NOT EXISTS promotions (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, year_id uuid NOT NULL, section_id uuid,
 code text NOT NULL CHECK(code ~ '^[A-Z0-9]{1,4}$'), name text NOT NULL, level int NOT NULL CHECK(level>0),
 capacity int CHECK(capacity>0), monthly_fee numeric(16,2) NOT NULL CHECK(monthly_fee>=0),
 active boolean NOT NULL DEFAULT true, next_promotion_code text,
 FOREIGN KEY(institution_id,year_id) REFERENCES academic_years(institution_id,id),
 FOREIGN KEY(institution_id,section_id) REFERENCES sections(institution_id,id),
 UNIQUE(institution_id,year_id,code), UNIQUE(institution_id,id)
);
CREATE TABLE IF NOT EXISTS promotion_fees (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL, promotion_id uuid NOT NULL,
 kind text NOT NULL CHECK(kind IN ('Inscription','Examen','Autre')), label text NOT NULL, amount numeric(16,2) NOT NULL CHECK(amount>=0), due_date date NOT NULL,
 FOREIGN KEY(institution_id,promotion_id) REFERENCES promotions(institution_id,id),
 UNIQUE(institution_id,promotion_id,kind,label)
);
COMMIT;
