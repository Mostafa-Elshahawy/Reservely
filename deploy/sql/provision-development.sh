#!/usr/bin/env bash
set -euo pipefail

# SQLCMD expands these variables directly into SQL string literals.
export LC_ALL=C
for password in "$AUTH_DB_PASSWORD" "$BACKEND_DB_PASSWORD" "$INVENTORY_DB_PASSWORD"; do
  if [[ ! $password =~ ^[a-zA-Z0-9!_.-]{16,128}$ || $password == replace_* || $password == "$SQLCMDPASSWORD" ]]; then
    echo 'Set distinct SQL service passwords according to .env.example.' >&2
    exit 1
  fi
done
[[ $AUTH_DB_PASSWORD != "$BACKEND_DB_PASSWORD" && $INVENTORY_DB_PASSWORD != "$BACKEND_DB_PASSWORD" && $INVENTORY_DB_PASSWORD != "$AUTH_DB_PASSWORD" ]] || exit 1
exec /opt/mssql-tools18/bin/sqlcmd -C -b -S "$1" -U sa -i provision-development.sql
