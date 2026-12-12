create table tools (
    id                 text collate "C" primary key,
    -- Stored upper-cased, so equal tags compare equal case-insensitively (TOOL-2).
    asset_tag          text collate "C" not null,
    name               text not null,
    -- Simple lower-case mappings, computed by the server, for search (TOOL-7 q) and the name sort.
    name_lower         text collate "C" not null,
    description        text,
    description_lower  text collate "C",
    category           text not null
                       check (category in ('hand-tools', 'power-tools', 'garden', 'ladders', 'cleaning', 'automotive', 'other')),
    -- Distinct and in ordinal order, as returned.
    tags               text[] collate "C" not null,
    condition          text not null check (condition in ('new', 'good', 'worn', 'broken')),
    daily_fee_cents    bigint not null,
    deposit_cents      bigint not null,
    retired            boolean not null default false,
    created_at         timestamptz not null
);

-- TOOL-2/TOOL-5: asset tags are unique among tools that are not retired, also under concurrent writes.
create unique index tools_active_asset_tag_key on tools (asset_tag) where not retired;

-- Keyset pagination for each TOOL-7 sort; ties are broken by id.
create index tools_name_lower_id on tools (name_lower, id);
create index tools_daily_fee_cents_id on tools (daily_fee_cents, id);
create index tools_created_at_id on tools (created_at, id);
