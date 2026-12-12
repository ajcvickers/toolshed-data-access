-- PAGE-1: cursors never expire, so instead of purging them, a page boundary that was already issued is given its
-- existing cursor again (Infrastructure/Paging.cs). The boundary is a hash of the endpoint, filter key, last sort key
-- and last id, computed by Pager.IssueAsync.
--
-- The column is nullable and not backfilled. A cursor issued before this script (or by an older binary, which doesn't
-- set the column) still works; it just isn't reused, so its boundary gets one more row the next time it is issued.
-- That keeps the script a quick metadata change on a large table, and keeps an older binary working against it.
ALTER TABLE page_cursors ADD COLUMN boundary bytea;
CREATE INDEX page_cursors_boundary ON page_cursors (boundary) WHERE boundary IS NOT NULL;
