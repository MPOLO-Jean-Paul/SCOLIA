-- Métadonnées d'établissement et versions des installations ; aucune donnée de compte scolaire.
ALTER TABLE schools ADD COLUMN local_school_id TEXT;
ALTER TABLE schools ADD COLUMN official_code TEXT;
ALTER TABLE schools ADD COLUMN short_name TEXT;
ALTER TABLE schools ADD COLUMN institution_type TEXT;
ALTER TABLE schools ADD COLUMN country TEXT;
ALTER TABLE schools ADD COLUMN province TEXT;
ALTER TABLE schools ADD COLUMN city TEXT;
ALTER TABLE schools ADD COLUMN contact_phone TEXT;
ALTER TABLE schools ADD COLUMN contact_email TEXT;
ALTER TABLE schools ADD COLUMN registration_mode TEXT NOT NULL DEFAULT 'invitation';
CREATE INDEX IF NOT EXISTS ix_school_local_identity ON schools(local_school_id);

ALTER TABLE server_devices ADD COLUMN app_version TEXT;
ALTER TABLE server_devices ADD COLUMN platform TEXT;
ALTER TABLE server_devices ADD COLUMN device_role TEXT NOT NULL DEFAULT 'server';
CREATE TABLE IF NOT EXISTS client_installations(
  school_id TEXT NOT NULL REFERENCES schools(id) ON DELETE CASCADE,
  installation_hash TEXT NOT NULL,
  device_name TEXT NOT NULL,
  app_version TEXT,
  platform TEXT,
  first_seen INTEGER NOT NULL,
  last_seen INTEGER NOT NULL,
  PRIMARY KEY(school_id,installation_hash)
);

CREATE TABLE IF NOT EXISTS automatic_registrations(
  installation_hash TEXT PRIMARY KEY,
  token_hash TEXT NOT NULL UNIQUE,
  school_id TEXT NOT NULL REFERENCES schools(id) ON DELETE CASCADE,
  created_at INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS registration_limits(
  bucket TEXT PRIMARY KEY,
  request_count INTEGER NOT NULL,
  created_at INTEGER NOT NULL
);
CREATE TABLE IF NOT EXISTS owner_notifications(
  id TEXT PRIMARY KEY,
  kind TEXT NOT NULL,
  school_id TEXT NOT NULL REFERENCES schools(id) ON DELETE CASCADE,
  installation_hash TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  read_at INTEGER,
  push_at INTEGER,
  delivery_attempts INTEGER NOT NULL DEFAULT 0,
  next_delivery_at INTEGER NOT NULL DEFAULT 0,
  UNIQUE(kind,school_id,installation_hash)
);
CREATE INDEX IF NOT EXISTS ix_owner_notification_recent ON owner_notifications(created_at DESC,id);
CREATE INDEX IF NOT EXISTS ix_owner_notification_pending ON owner_notifications(next_delivery_at,push_at);
CREATE TABLE IF NOT EXISTS owner_push_subscriptions(
  id TEXT PRIMARY KEY,
  provider TEXT NOT NULL,
  subscription_ciphertext TEXT NOT NULL,
  created_at INTEGER NOT NULL,
  last_success_at INTEGER,
  failed_attempts INTEGER NOT NULL DEFAULT 0
);
CREATE TABLE IF NOT EXISTS owner_notification_receipts(
  notification_id TEXT NOT NULL REFERENCES owner_notifications(id) ON DELETE CASCADE,
  subscription_id TEXT NOT NULL REFERENCES owner_push_subscriptions(id) ON DELETE CASCADE,
  delivered_at INTEGER NOT NULL,
  PRIMARY KEY(notification_id,subscription_id)
);
