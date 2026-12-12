create table loans (
    id                text collate "C" primary key,
    tool_id           text collate "C" not null references tools (id),
    member_id         text collate "C" not null references members (id),
    -- Null for walk-ins; a reservation becomes at most one loan.
    reservation_id    text collate "C" unique references reservations (id),
    checkout_date     date not null,
    due_date          date not null,
    returned_date     date,
    return_condition  text check (return_condition in ('new', 'good', 'worn', 'broken')),
    -- Fixed per FEE-1.
    daily_fee_cents   bigint not null,
    deposit_cents     bigint not null,
    deposit_status    text not null check (deposit_status in ('held', 'released', 'forfeited')),
    status            text not null check (status in ('active', 'returned'))
);

-- LOAN-6 order: checkout_date descending, then id ascending.
create index loans_checkout_date_id on loans (checkout_date desc, id);
-- Active items per member (RES-3 rule 4) and blocking intervals per tool (RES-6). A tool has at most one active loan; the
-- tool row lock taken by every checkout already guarantees it, and this index is the backstop.
create index loans_active_member on loans (member_id) where status = 'active';
create unique index loans_active_tool on loans (tool_id) where status = 'active';

alter table reservations add foreign key (loan_id) references loans (id);
alter table ledger_entries add foreign key (loan_id) references loans (id);
