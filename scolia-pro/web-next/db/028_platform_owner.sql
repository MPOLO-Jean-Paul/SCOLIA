BEGIN;
ALTER TABLE institutions ADD COLUMN IF NOT EXISTS access_state text NOT NULL DEFAULT 'active' CHECK(access_state IN ('active','readonly','suspended'));
CREATE TABLE platform_state(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),initialized_at timestamptz);
INSERT INTO platform_state(singleton) VALUES(true);
CREATE TABLE platform_owner(singleton boolean PRIMARY KEY DEFAULT true CHECK(singleton),name text NOT NULL,email text NOT NULL CHECK(email=lower(email)),password_hash text NOT NULL,totp_cipher text NOT NULL,last_step bigint NOT NULL,recovery_hash text NOT NULL,created_at timestamptz NOT NULL DEFAULT now());
CREATE TABLE platform_enrollment(token_hash text PRIMARY KEY,name text NOT NULL,email text NOT NULL,password_hash text NOT NULL,totp_cipher text NOT NULL,expires_at timestamptz NOT NULL);
CREATE TABLE platform_sessions(token_hash text PRIMARY KEY,expires_at timestamptz NOT NULL);
CREATE TABLE platform_audit(id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY,action text NOT NULL,institution_id uuid REFERENCES institutions(id),previous_state text,next_state text,created_at timestamptz NOT NULL DEFAULT now());
CREATE FUNCTION scolia_tenant_write_guard() RETURNS trigger LANGUAGE plpgsql AS $$
DECLARE tenant uuid; state text;
BEGIN
 IF TG_OP='DELETE' THEN tenant:=OLD.institution_id; ELSE tenant:=NEW.institution_id; END IF;
 IF TG_OP='UPDATE' AND NEW.institution_id IS DISTINCT FROM OLD.institution_id THEN RAISE EXCEPTION 'Tenant change forbidden' USING ERRCODE='42501'; END IF;
 SELECT access_state INTO state FROM institutions WHERE id=tenant FOR SHARE;
 IF state IS DISTINCT FROM 'active' THEN RAISE EXCEPTION 'Institution read only or suspended' USING ERRCODE='42501'; END IF;
 IF TG_OP='DELETE' THEN RETURN OLD; END IF; RETURN NEW;
END $$;
DO $$
DECLARE tbl record;
BEGIN
 FOR tbl IN SELECT c.table_schema,c.table_name FROM information_schema.columns c JOIN information_schema.tables t USING(table_schema,table_name)
 WHERE c.table_schema='public' AND c.column_name='institution_id' AND t.table_type='BASE TABLE'
 AND c.table_name NOT IN ('sessions','audit_events','institution_setup_codes','platform_audit')
 LOOP
 EXECUTE format('CREATE TRIGGER scolia_tenant_write_guard BEFORE INSERT OR UPDATE OR DELETE ON %I.%I FOR EACH ROW EXECUTE FUNCTION scolia_tenant_write_guard()',tbl.table_schema,tbl.table_name);
 END LOOP;
END $$;
COMMIT;
