#!/bin/sh
# Prepares the shared PostgreSQL server for the project's services (specs/005-catalog-events research R2, FR-015):
# one role and one database per service, the role owning its database, and CONNECT revoked from PUBLIC so each
# service's user reaches only its own database. Runs on every `docker compose up` (service postgres-setup) and in the
# integration tests. Idempotent: a second run changes nothing and never drops data; a changed password is applied.
#
# Connects as the superuser through the standard variables PGHOST, PGUSER, PGPASSWORD (and PGPORT if set).
#
# Adding a service: append a line "<database and role name> <variable holding its password>" to SERVICES below and
# pass that variable to postgres-setup in docker-compose.yml. POSTGRES_SERVICES replaces the list (used by tests).
set -eu

SERVICES="${POSTGRES_SERVICES:-connector CONNECTOR_DB_PASSWORD}"

fail() {
  echo "postgres-setup: $*" >&2
  exit 1
}

run_sql() {
  # ON_ERROR_STOP makes any failed statement fail the script. Values reach SQL only as psql variables, which psql quotes.
  psql --no-psqlrc --quiet --set ON_ERROR_STOP=1 --dbname postgres "$@"
}

# Check every line before changing anything, so a missing password leaves the server as it was.
echo "$SERVICES" | while read -r name variable; do
  [ -z "$name" ] && continue
  echo "$name" | grep -Eq '^[a-z_][a-z0-9_]*$' || fail "invalid service name \"$name\" (lower-case letters, digits, _)"
  echo "$variable" | grep -Eq '^[A-Z_][A-Z0-9_]*$' || fail "invalid password variable name for $name"
  eval "password=\${$variable-}"
  # shellcheck disable=SC2154 # set by the eval above
  [ -n "$(printf '%s' "$password" | tr -d '[:space:]')" ] || fail "$variable is required (the password of $name). Set it in the environment."
done

echo "$SERVICES" | while read -r name variable; do
  [ -z "$name" ] && continue
  eval "password=\${$variable}"
  run_sql --set name="$name" --set password="$password" <<'SQL'
SELECT format('CREATE ROLE %I LOGIN', :'name')
WHERE NOT EXISTS (SELECT 1 FROM pg_roles WHERE rolname = :'name') \gexec
SELECT format('ALTER ROLE %I WITH LOGIN PASSWORD %L', :'name', :'password') \gexec
SELECT format('CREATE DATABASE %I OWNER %I', :'name', :'name')
WHERE NOT EXISTS (SELECT 1 FROM pg_database WHERE datname = :'name') \gexec
SELECT format('REVOKE CONNECT ON DATABASE %I FROM PUBLIC', :'name') \gexec
SELECT format('GRANT CONNECT ON DATABASE %I TO %I', :'name', :'name') \gexec
SQL
  echo "postgres-setup: database and role \"$name\" ready"
done

run_sql <<'SQL'
REVOKE CONNECT ON DATABASE postgres FROM PUBLIC;
REVOKE CONNECT ON DATABASE template1 FROM PUBLIC;
SQL
echo "postgres-setup: done"
