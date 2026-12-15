BEGIN;
ALTER TABLE receipts ADD COLUMN IF NOT EXISTS cancelled_at timestamptz, ADD COLUMN IF NOT EXISTS cancelled_by uuid, ADD COLUMN IF NOT EXISTS cancellation_reason text;
DO $$ BEGIN
 IF NOT EXISTS (SELECT 1 FROM pg_constraint WHERE conname='receipt_cancel_actor_fk' AND conrelid='receipts'::regclass) THEN
 ALTER TABLE receipts ADD CONSTRAINT receipt_cancel_actor_fk FOREIGN KEY(institution_id,cancelled_by) REFERENCES accounts(institution_id,id);
 END IF;
END $$;
CREATE INDEX IF NOT EXISTS receipts_institution_date_idx ON receipts(institution_id,payment_date,status);
COMMIT;
