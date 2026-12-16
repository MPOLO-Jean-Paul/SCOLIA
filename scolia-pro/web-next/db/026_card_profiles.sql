BEGIN;
CREATE TABLE IF NOT EXISTS school_card_profiles (
 institution_id uuid PRIMARY KEY REFERENCES institutions(id),
 logo_png bytea NOT NULL CHECK(octet_length(logo_png) BETWEEN 1 AND 1048576),
 institute text NOT NULL DEFAULT '', ministry text NOT NULL DEFAULT '', direction text NOT NULL DEFAULT '', division text NOT NULL DEFAULT '',
 address text NOT NULL DEFAULT '', city_zone text NOT NULL DEFAULT '', country text NOT NULL DEFAULT '', email text NOT NULL DEFAULT '', website text NOT NULL DEFAULT '',
 updated_at timestamptz NOT NULL DEFAULT now(),
 updated_by uuid NOT NULL,
 FOREIGN KEY(institution_id,updated_by) REFERENCES accounts(institution_id,id)
);
COMMIT;
