-- IDEM-2..6: one row per (calling member, key). A row with completed = false is a claim whose request is still being
-- processed; a completed row holds the stored response. A row expires 24 hours after arrived_at (IDEM-5) and is then
-- replaced by the next request with the same key.
create table idempotency_keys (
    member_id     text collate "C" not null references members (id),
    key           text collate "C" not null,
    fingerprint   bytea not null,
    arrived_at    timestamptz not null,
    completed     boolean not null,
    status        int,
    content_type  text,
    body          bytea,
    location      text,
    primary key (member_id, key)
);
