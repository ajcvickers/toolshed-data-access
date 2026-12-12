-- Expired idempotency records are purged in the background (Infrastructure/Housekeeping.cs).
CREATE INDEX idempotency_records_created_at ON idempotency_records (created_at);

-- Each claim of a key, a takeover included, gets its own id, and storing or releasing a claim matches on it
-- (Infrastructure/Idempotency.cs). The default keeps an INSERT that doesn't name the column working.
ALTER TABLE idempotency_records ADD COLUMN claim_id uuid NOT NULL DEFAULT gen_random_uuid();
