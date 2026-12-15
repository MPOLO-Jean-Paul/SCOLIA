BEGIN;
CREATE TABLE IF NOT EXISTS institutions (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), slug text UNIQUE NOT NULL CHECK(slug ~ '^[a-z0-9-]{3,60}$'),
 name text NOT NULL, kind text NOT NULL CHECK(kind IN ('ITM','IEM','EPST','ESU')), created_at timestamptz DEFAULT now()
);
CREATE TABLE IF NOT EXISTS accounts (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 email text NOT NULL CHECK(email=lower(email)), name text NOT NULL,
 role text NOT NULL CHECK(role IN ('admin','secretary','accountant','teacher','promoter')),
 password_hash text NOT NULL, active boolean NOT NULL DEFAULT true, UNIQUE(institution_id,email), UNIQUE(institution_id,id)
);
CREATE TABLE IF NOT EXISTS invitations (
 token_hash text PRIMARY KEY, institution_id uuid NOT NULL REFERENCES institutions(id), email text NOT NULL,
 role text NOT NULL CHECK(role IN ('admin','secretary','accountant','teacher','promoter')),
 expires_at timestamptz NOT NULL, used_at timestamptz, created_by uuid,
 FOREIGN KEY(institution_id,created_by) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS sessions (
 token_hash text PRIMARY KEY, institution_id uuid NOT NULL, account_id uuid NOT NULL,
 expires_at timestamptz NOT NULL, FOREIGN KEY(institution_id,account_id) REFERENCES accounts(institution_id,id) ON DELETE CASCADE
);
CREATE INDEX IF NOT EXISTS sessions_expiry ON sessions(expires_at);
CREATE TABLE IF NOT EXISTS login_limits (
 key text PRIMARY KEY, window_start timestamptz NOT NULL, attempts integer NOT NULL
);
CREATE TABLE IF NOT EXISTS audit_events (
 id bigint GENERATED ALWAYS AS IDENTITY PRIMARY KEY, institution_id uuid NOT NULL REFERENCES institutions(id),
 actor_id uuid, action text NOT NULL, subject_id text, created_at timestamptz NOT NULL DEFAULT now(),
 FOREIGN KEY(institution_id,actor_id) REFERENCES accounts(institution_id,id)
);
CREATE TABLE IF NOT EXISTS learners (
 id uuid PRIMARY KEY DEFAULT gen_random_uuid(), institution_id uuid NOT NULL REFERENCES institutions(id),
 matricule text NOT NULL, nom text NOT NULL, postnom text NOT NULL, prenom text NOT NULL,
 created_at timestamptz DEFAULT now(), UNIQUE(institution_id,matricule), UNIQUE(institution_id,id)
);
COMMIT;
