#!/usr/bin/env bash
# Only the disposable database created by the GitHub Actions service.
set -euo pipefail
[[ "${SCOLIA_TEST_DATABASE:-}" == disposable && "${DATABASE_URL:-}" == 'postgresql://scolia:synthetic_test_only@127.0.0.1:5432/scolia_test' && "${GITHUB_ACTIONS:-}" == true ]]
[[ "${POSTGRES_CONTAINER:-}" =~ ^[a-f0-9]{64}$ ]]
source_db=scolia_test
restore_db=scolia_restore_test
tmp=$(mktemp -d)
cleanup() {
  docker exec "$POSTGRES_CONTAINER" dropdb -U scolia --if-exists "$restore_db" >/dev/null 2>&1 || true
  rm -rf "$tmp"
}
trap cleanup EXIT
psql_db() { docker exec -i "$POSTGRES_CONTAINER" psql -X -v ON_ERROR_STOP=1 -U scolia -d "$1" "${@:2}"; }
# Ensure we have a populated fixture rather than accidentally testing an empty database.
[[ $(psql_db "$source_db" -Atc 'SELECT count(*) >= 2 FROM institutions') == t ]]
[[ $(psql_db "$source_db" -Atc 'SELECT count(*) > 0 FROM learners') == t ]]
[[ $(psql_db "$source_db" -Atc 'SELECT count(*) > 0 FROM receipts') == t ]]
docker exec "$POSTGRES_CONTAINER" pg_dump -U scolia -Fc --no-owner --no-acl "$source_db" > "$tmp/backup.dump"
docker exec "$POSTGRES_CONTAINER" createdb -U scolia -T template0 "$restore_db"
docker exec -i "$POSTGRES_CONTAINER" pg_restore -U scolia --exit-on-error --single-transaction --no-owner --no-acl -d "$restore_db" < "$tmp/backup.dump"
# Canonical row hashes include all columns. Sort hashes so physical row order is irrelevant.
# The manifest is temporary and never uploaded, even though all rows are synthetic.
manifest() {
  psql_db "$1" -At <<'SQL'
SELECT format('SELECT %L, count(*), md5(coalesce(string_agg(md5(to_jsonb(t)::text), '''' ORDER BY md5(to_jsonb(t)::text)), '''')) FROM %I.%I AS t;',
              schemaname||'.'||tablename,schemaname,tablename)
FROM pg_tables WHERE schemaname='public' ORDER BY tablename
\gexec
SELECT 'sequence:'||schemaname||'.'||sequencename, last_value FROM pg_sequences WHERE schemaname='public' ORDER BY sequencename;
SQL
}
manifest "$source_db" > "$tmp/source.txt"
manifest "$restore_db" > "$tmp/restore.txt"
cmp -s "$tmp/source.txt" "$tmp/restore.txt" || { echo 'Échec : contenu restauré différent de la source.' >&2; exit 1; }
# Compare schema-only dumps, ignoring pg_dump's random restrict/unrestrict tokens.
schema() {
  docker exec "$POSTGRES_CONTAINER" pg_dump -U scolia --schema-only --no-owner --no-acl "$1" |
    sed -E '/^\\(un)?restrict /d'
}
schema "$source_db" > "$tmp/source-schema.sql"
schema "$restore_db" > "$tmp/restore-schema.sql"
cmp -s "$tmp/source-schema.sql" "$tmp/restore-schema.sql" || { echo 'Échec : schéma restauré différent de la source.' >&2; exit 1; }
mkdir -p design-captures
printf 'Restauration PostgreSQL fictive : OK\nTables vérifiées : %s\nSchéma, contenu des tables et valeurs des séquences : concordants.\n' "$(psql_db "$source_db" -Atc "SELECT count(*) FROM pg_tables WHERE schemaname='public'")" | tee design-captures/restore-test.txt
