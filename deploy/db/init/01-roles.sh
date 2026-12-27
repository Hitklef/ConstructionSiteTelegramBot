#!/bin/bash
# Three PostgreSQL roles with least privilege (SECURITY §2, plan/04 §4), created once when the db volume is initialised.
#
#   ibk_owner        owns the database and every schema; used only by the migrations runner, the seeders and the
#                    maintenance/backup jobs (Database__Migrations). CREATEROLE so that it can heal a missing role itself.
#   ibk_runtime      the application (Database__App): SELECT/INSERT/UPDATE, no DELETE on business tables, no DDL;
#                    statement_timeout 10s, idle_in_transaction_session_timeout 30s, lock_timeout 5s.
#   ibk_reports_ro   report execution (Database__ReportsReadOnly): read-only transactions, statement_timeout 5s.
#
# Passwords come from the compose environment (.env): IBK_DB_OWNER_PASSWORD, IBK_DB_RUNTIME_PASSWORD, IBK_DB_REPORTS_PASSWORD.
# The grants themselves are applied by the application's migrations runner after every schema change, never here.
# An already initialised database is not touched by this script: the runner creates missing roles without a password and
# the runbook has the `ALTER ROLE ... LOGIN PASSWORD` one-liner.
set -euo pipefail

: "${IBK_DB_OWNER_PASSWORD:?IBK_DB_OWNER_PASSWORD is required (deploy/.env)}"
: "${IBK_DB_RUNTIME_PASSWORD:?IBK_DB_RUNTIME_PASSWORD is required (deploy/.env)}"
: "${IBK_DB_REPORTS_PASSWORD:?IBK_DB_REPORTS_PASSWORD is required (deploy/.env)}"

psql --username "$POSTGRES_USER" --dbname "$POSTGRES_DB" --set ON_ERROR_STOP=1 \
     --set owner_password="$IBK_DB_OWNER_PASSWORD" \
     --set runtime_password="$IBK_DB_RUNTIME_PASSWORD" \
     --set reports_password="$IBK_DB_REPORTS_PASSWORD" \
     --set dbname="$POSTGRES_DB" <<'SQL'
CREATE ROLE ibk_owner LOGIN PASSWORD :'owner_password' CREATEROLE;
CREATE ROLE ibk_runtime LOGIN PASSWORD :'runtime_password';
CREATE ROLE ibk_reports_ro LOGIN PASSWORD :'reports_password';

-- Session limits, enforced by the server for every connection of these roles.
ALTER ROLE ibk_runtime SET statement_timeout = '10s';
ALTER ROLE ibk_runtime SET idle_in_transaction_session_timeout = '30s';
ALTER ROLE ibk_runtime SET lock_timeout = '5s';
ALTER ROLE ibk_reports_ro SET default_transaction_read_only = 'on';
ALTER ROLE ibk_reports_ro SET statement_timeout = '5s';

-- The application database belongs to ibk_owner; nobody else may create objects in it.
ALTER DATABASE :"dbname" OWNER TO ibk_owner;
REVOKE ALL ON DATABASE :"dbname" FROM PUBLIC;
GRANT CONNECT ON DATABASE :"dbname" TO ibk_owner, ibk_runtime, ibk_reports_ro;
ALTER SCHEMA public OWNER TO ibk_owner;
REVOKE ALL ON SCHEMA public FROM PUBLIC;
SQL

echo "IBK: roles ibk_owner, ibk_runtime and ibk_reports_ro created; grants are applied by the application on start."
