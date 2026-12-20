#!/usr/bin/env bash
set -euo pipefail

# SQLCMD expands these variables directly into SQL string literals.
export LC_ALL=C
declare -A seen=()
for password in "$AUTH_DB_PASSWORD" "$BACKEND_DB_PASSWORD" "$INVENTORY_DB_PASSWORD" "$NOTIFICATION_DB_PASSWORD"; do
  if [[ ! $password =~ ^[a-zA-Z0-9!_.-]{16,128}$ || $password == replace_* || $password == "$SQLCMDPASSWORD" || -n ${seen[$password]:-} ]]; then
    echo 'Set distinct SQL service passwords according to .env.example.' >&2
    exit 1
  fi
  seen[$password]=1
done
exec /opt/mssql-tools18/bin/sqlcmd -C -b -S "$1" -U sa -i provision-development.sql
