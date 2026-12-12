-- Stage 1 schema. Plain SQL, applied once by Infrastructure/Migrator.cs. Never edit after release: add a new script.
--
-- Conventions:
--   * ids are text COLLATE "C" so that id tiebreaks sort by code point (GEN-10);
--   * money is bigint cents (GEN-5); dates are date; timestamps are timestamptz written at whole seconds (GEN-4);
--   * enum columns carry CHECK constraints with the spec's values.

CREATE TABLE members (
    id               text COLLATE "C" PRIMARY KEY,
    email            text        NOT NULL,
    display_name     text        NOT NULL,
    role             text        NOT NULL CHECK (role IN ('member', 'staff', 'admin')),
    status           text        NOT NULL CHECK (status IN ('active', 'suspended')),
    api_key_hash     text        NOT NULL UNIQUE,
    is_builtin_admin boolean     NOT NULL DEFAULT false,
    version          integer     NOT NULL DEFAULT 1,
    created_at       timestamptz NOT NULL
);

-- MEM-2: emails are unique under Unicode simple case folding; pg_c_utf8 lower() is exactly that mapping.
CREATE UNIQUE INDEX members_email_unique ON members (lower(email COLLATE pg_c_utf8));
CREATE INDEX members_created_at ON members (created_at, id);

CREATE TABLE tools (
    id              text COLLATE "C" PRIMARY KEY,
    asset_tag       text        NOT NULL,
    name            text        NOT NULL,
    description     text,
    category        text        NOT NULL CHECK (category IN
                        ('hand-tools', 'power-tools', 'garden', 'ladders', 'cleaning', 'automotive', 'other')),
    tags            text[]      NOT NULL DEFAULT '{}',
    condition       text        NOT NULL CHECK (condition IN ('new', 'good', 'worn', 'broken')),
    daily_fee_cents bigint      NOT NULL,
    deposit_cents   bigint      NOT NULL,
    retired         boolean     NOT NULL DEFAULT false,
    version         integer     NOT NULL DEFAULT 1,
    created_at      timestamptz NOT NULL
);

-- TOOL-2: asset tags are stored upper-cased (ASCII by pattern) and unique among tools that are not retired.
CREATE UNIQUE INDEX tools_asset_tag_unique ON tools (asset_tag) WHERE NOT retired;
CREATE INDEX tools_tags ON tools USING gin (tags);

CREATE TABLE reservations (
    id              text COLLATE "C" PRIMARY KEY,
    tool_id         text COLLATE "C" NOT NULL REFERENCES tools (id),
    member_id       text COLLATE "C" NOT NULL REFERENCES members (id),
    start_date      date        NOT NULL,
    end_date        date        NOT NULL,
    daily_fee_cents bigint      NOT NULL,
    status          text        NOT NULL CHECK (status IN ('reserved', 'checked-out', 'cancelled', 'expired')),
    created_at      timestamptz NOT NULL,
    loan_id         text COLLATE "C" UNIQUE
);

CREATE INDEX reservations_tool_status ON reservations (tool_id, status);
CREATE INDEX reservations_member_status ON reservations (member_id, status);
CREATE INDEX reservations_start ON reservations (start_date, id);
-- RES-8: the expiry sweep looks only at reservations still 'reserved'.
CREATE INDEX reservations_reserved_start ON reservations (start_date) WHERE status = 'reserved';

CREATE TABLE loans (
    id               text COLLATE "C" PRIMARY KEY,
    tool_id          text COLLATE "C" NOT NULL REFERENCES tools (id),
    member_id        text COLLATE "C" NOT NULL REFERENCES members (id),
    reservation_id   text COLLATE "C" UNIQUE REFERENCES reservations (id),
    checkout_date    date   NOT NULL,
    due_date         date   NOT NULL,
    returned_date    date,
    return_condition text CHECK (return_condition IN ('new', 'good', 'worn', 'broken')),
    daily_fee_cents  bigint NOT NULL,
    deposit_cents    bigint NOT NULL,
    deposit_status   text   NOT NULL CHECK (deposit_status IN ('held', 'released', 'forfeited')),
    status           text   NOT NULL CHECK (status IN ('active', 'returned'))
);

ALTER TABLE reservations ADD CONSTRAINT reservations_loan_fk FOREIGN KEY (loan_id) REFERENCES loans (id);

CREATE INDEX loans_tool_status ON loans (tool_id, status);
CREATE INDEX loans_member_status ON loans (member_id, status);
CREATE INDEX loans_checkout ON loans (checkout_date DESC, id);

CREATE TABLE ledger_entries (
    id              text COLLATE "C" PRIMARY KEY,
    member_id       text COLLATE "C" NOT NULL REFERENCES members (id),
    type            text        NOT NULL CHECK (type IN ('rental-fee', 'late-fee', 'no-show-fee', 'payment', 'waiver')),
    amount_cents    bigint      NOT NULL,
    posted_at       timestamptz NOT NULL,
    loan_id         text COLLATE "C" REFERENCES loans (id),
    reservation_id  text COLLATE "C" REFERENCES reservations (id),
    waives_entry_id text COLLATE "C" REFERENCES ledger_entries (id)
);

CREATE INDEX ledger_member_posted ON ledger_entries (member_id, posted_at, id);
CREATE INDEX ledger_posted ON ledger_entries (posted_at);
-- LED-5: an entry is waived at most once.
CREATE UNIQUE INDEX ledger_one_waiver_per_entry ON ledger_entries (waives_entry_id) WHERE waives_entry_id IS NOT NULL;
-- RES-8: the no-show fee is posted exactly once per reservation.
CREATE UNIQUE INDEX ledger_one_no_show_per_reservation ON ledger_entries (reservation_id) WHERE type = 'no-show-fee';

-- §7: stored responses of idempotent requests, scoped to the calling member.
CREATE TABLE idempotency_records (
    member_id    text COLLATE "C" NOT NULL,
    key          text COLLATE "C" NOT NULL,
    fingerprint  text        NOT NULL,
    created_at   timestamptz NOT NULL,
    state        text        NOT NULL CHECK (state IN ('in-progress', 'complete')),
    status_code  integer,
    body         bytea,
    location     text,
    content_type text,
    PRIMARY KEY (member_id, key)
);

-- §9: issued pagination cursors. The id is the opaque cursor handed to clients.
CREATE TABLE page_cursors (
    id         text COLLATE "C" PRIMARY KEY,
    endpoint   text        NOT NULL,
    filter_key text        NOT NULL,
    last_key   text        NOT NULL,
    last_id    text COLLATE "C" NOT NULL,
    created_at timestamptz NOT NULL
);

-- OPS-3: the test clock, persisted so that it survives a restart. One row.
CREATE TABLE app_state (
    id                integer PRIMARY KEY CHECK (id = 1),
    clock_value       timestamptz,
    clock_set_at_real timestamptz
);

INSERT INTO app_state (id) VALUES (1);
