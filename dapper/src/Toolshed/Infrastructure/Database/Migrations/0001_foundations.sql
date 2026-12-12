-- Every id and other string that is sorted or compared ordinally uses COLLATE "C" (GEN-10); the database default
-- collation is en_US.utf8.

create table members (
    id                  text collate "C" primary key,
    email               text not null,
    -- Simple lower-case mapping, computed by the server, for case-insensitive uniqueness (MEM-2) and search (MEM-6).
    email_lower         text collate "C" not null unique,
    display_name        text not null,
    display_name_lower  text collate "C" not null,
    role                text not null check (role in ('member', 'staff', 'admin')),
    status              text not null check (status in ('active', 'suspended')),
    is_builtin_admin    boolean not null default false,
    -- SHA-256 of the API key; keys themselves are never stored.
    api_key_hash        bytea not null unique,
    created_at          timestamptz not null
);

create index members_created_at_id on members (created_at, id);

-- Created here because every member resource carries balanceCents (LED-3). The foreign keys for loan_id and
-- reservation_id are added by the migrations that create those tables.
create table ledger_entries (
    id               text collate "C" primary key,
    member_id        text collate "C" not null references members (id),
    type             text not null
                     check (type in ('rental-fee', 'late-fee', 'no-show-fee', 'payment', 'waiver')),
    amount_cents     bigint not null,
    posted_at        timestamptz not null,
    loan_id          text collate "C",
    reservation_id   text collate "C",
    -- Unique: an entry can be waived at most once (LED-5).
    waives_entry_id  text collate "C" unique references ledger_entries (id)
);

create index ledger_entries_member_posted on ledger_entries (member_id, posted_at, id);

-- Server state that survives /_test/reset: the test clock (OPS-3) and the key that signs pagination cursors (PAGE-3).
create table app_state (
    id               int primary key check (id = 1),
    -- Set clock minus real clock, in .NET ticks (100 ns); null when the real clock is in use.
    clock_offset_ticks  bigint,
    cursor_key       bytea not null
);

-- gen_random_uuid() is built in and cryptographically random; two of them give a 32-byte key.
insert into app_state (id, clock_offset_ticks, cursor_key)
values (1, null, decode(replace(gen_random_uuid()::text || gen_random_uuid()::text, '-', ''), 'hex'));
