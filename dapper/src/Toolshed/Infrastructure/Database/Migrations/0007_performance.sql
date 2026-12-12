-- Descending tool sorts order by (column desc, id asc), which the ascending indexes in 0002 can't serve in one scan.
create index tools_name_lower_desc_id on tools (name_lower desc, id);
create index tools_daily_fee_cents_desc_id on tools (daily_fee_cents desc, id);
create index tools_created_at_desc_id on tools (created_at desc, id);

-- REP-1 revenue reads the entries posted in a date range, across all members.
create index ledger_entries_posted_at on ledger_entries (posted_at);
