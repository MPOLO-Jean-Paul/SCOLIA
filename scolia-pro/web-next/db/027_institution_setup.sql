BEGIN;
CREATE TABLE IF NOT EXISTS institution_setup_codes (
 token_hash text PRIMARY KEY CHECK(token_hash ~ '^[0-9a-f]{64}$'),
 expires_at timestamptz NOT NULL,
 used_at timestamptz,
 institution_id uuid UNIQUE REFERENCES institutions(id),
 created_at timestamptz NOT NULL DEFAULT now(),
 CHECK ((used_at IS NULL)=(institution_id IS NULL))
);
COMMIT;
