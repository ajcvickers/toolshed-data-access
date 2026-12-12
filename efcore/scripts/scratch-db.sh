# Sourced by scripts that need a scratch database (v0.9 C-12). Dropping a database on the development server is slow
# and can hold up other connections, so scratch databases are reused: created the first time, emptied on each use, and
# never dropped. A lock file keeps two runs of the same script off the same database (waiting up to 10 minutes); the
# lock is released when the script exits. Launch long-lived children with {SCRATCH_LOCK_FD}>&- so they cannot hold it.
#
#   scratch_db NAME   uses database NAME, sets SCRATCH_DATABASE_URL to it. Needs DATABASE_URL (a role with CREATEDB).
scratch_db() {
  local name=$1 dev_url=$DATABASE_URL
  exec {SCRATCH_LOCK_FD}>"${XDG_RUNTIME_DIR:-/tmp}/$name.lock"
  flock -w 600 "$SCRATCH_LOCK_FD" || { echo "scratch database $name is still in use by another run" >&2; return 1; }
  if [[ "$(psql "$dev_url" -Atc "SELECT 1 FROM pg_database WHERE datname = '$name'")" != 1 ]]; then
    psql "$dev_url" -qc "CREATE DATABASE $name"
  fi
  SCRATCH_DATABASE_URL="${dev_url%/*}/$name"
  psql "$SCRATCH_DATABASE_URL" -q -v ON_ERROR_STOP=1 \
    -c "SET client_min_messages = warning; DROP SCHEMA IF EXISTS public CASCADE; CREATE SCHEMA public;"
}
