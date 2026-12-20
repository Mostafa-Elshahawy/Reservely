#!/bin/sh
set -eu
umask 077
exec python3 - <<'PY'
import base64
import json
import os
import sys
from http.client import HTTPConnection, HTTPSConnection
from pathlib import Path
from urllib.parse import urlsplit

origin = urlsplit(os.getenv("SEARCH_ELASTIC_ORIGIN", "http://elasticsearch:9200"))
password = os.environ["ELASTIC_PASSWORD"]
if not password or password.startswith("replace") or not origin.hostname or origin.username is not None or (
        origin.scheme != "https" and not (origin.scheme == "http" and
        origin.hostname in {"localhost", "127.0.0.1", "elasticsearch"})):
    sys.exit("Configure authenticated Elasticsearch. HTTPS is required outside development and CI.")
client = HTTPSConnection if origin.scheme == "https" else HTTPConnection
token = base64.b64encode(("elastic:" + password).encode()).decode()


def request(method, path, payload=None):
    conn = client(origin.hostname, origin.port, timeout=30)
    try:
        conn.request(method, "/" + path, json.dumps(payload) if payload else None,
                     {"Authorization": "Basic " + token, "Content-Type": "application/json"})
        result = conn.getresponse()
        if method == "HEAD" and result.status == 404:
            return False
        if result.status != 200:
            sys.exit(f"Search provisioning failed (HTTP {result.status}).")
        return True if method == "HEAD" else json.load(result)
    finally:
        conn.close()


coordination = "reservely-search-coordination"
if not request("HEAD", coordination):
    response = request("PUT", coordination, {
        "settings": {"number_of_shards": 1, "number_of_replicas": int(os.getenv("SEARCH_REPLICAS", "0"))},
        "mappings": {"dynamic": "strict", "properties": {
            "operationId": {"type": "keyword"}, "startedUtc": {"type": "date"}}}})
    if not response["acknowledged"] or not response["shards_acknowledged"]:
        sys.exit("Coordination index unavailable.")

output = Path(os.getenv("SEARCH_KEY_FILE", "/keys/search.env"))
with output.open("x") as keys:
    for role, permissions in {"api": ["read"], "projector": ["read", "index"],
                              "rebuild": ["read", "write", "manage"]}.items():
        grants = [{"names": ["reservely-flights", "reservely-flights-*"], "privileges": permissions}]
        if role != "api":
            grants.append({"names": [coordination], "privileges": ["read", "index", "delete"]})
        result = request("POST", "_security/api_key", {
            "name": "reservely-search-" + role, "expiration": "90d",
            "role_descriptors": {role: {"indices": grants}}})
        keys.write(f"SEARCH_{role.upper()}_KEY={result['encoded']}\n")
PY
