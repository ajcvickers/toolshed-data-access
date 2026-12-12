-- PAGE-1: sort keys too long to carry inside a 512-character cursor (a tool name of 100 four-byte characters), keyed
-- by their SHA-256. The cursor carries the digest instead. Cleared by /_test/reset with the rest of the data.
create table cursor_anchors (
    digest     bytea primary key,
    sort_keys  bytea not null
);
