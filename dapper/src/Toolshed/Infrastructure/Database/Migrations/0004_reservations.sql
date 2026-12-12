create table reservations (
    id               text collate "C" primary key,
    tool_id          text collate "C" not null references tools (id),
    member_id        text collate "C" not null references members (id),
    -- Half-open [start_date, end_date) (RES-5).
    start_date       date not null,
    end_date         date not null,
    -- The tool's fee when the reservation was made (FEE-1).
    daily_fee_cents  bigint not null,
    status           text not null check (status in ('reserved', 'checked-out', 'cancelled', 'expired')),
    created_at       timestamptz not null,
    -- The foreign key is added by the migration that creates loans.
    loan_id          text collate "C"
);

-- RES-10 order.
create index reservations_start_date_id on reservations (start_date, id);
-- Blocking intervals per tool (RES-6), active items per member (RES-3 rule 4) and the expiry sweep (RES-8) only ever
-- look at reservations that are still reserved.
create index reservations_reserved_tool on reservations (tool_id) where status = 'reserved';
create index reservations_reserved_member on reservations (member_id) where status = 'reserved';
create index reservations_reserved_start on reservations (start_date) where status = 'reserved';

alter table ledger_entries add foreign key (reservation_id) references reservations (id);
