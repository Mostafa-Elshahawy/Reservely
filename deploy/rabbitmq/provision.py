"""Provision a private development broker or an isolated CI vhost."""
import base64
import json
import os
import sys
from http.client import HTTPConnection, HTTPSConnection
from pathlib import Path
from urllib.parse import quote, urlsplit

endpoint = urlsplit(os.getenv("MESSAGING_TEST_MANAGEMENT", "http://rabbitmq:15672"))
vhost = os.getenv("MESSAGING_TEST_VHOST", "/reservely")
admin = os.environ["RABBITMQ_DEFAULT_USER"]
password = os.environ["RABBITMQ_DEFAULT_PASS"]
publishers = {owner.lower() + "_publisher": os.environ[owner + "_AMQP_PASSWORD"]
              for owner in ("INVENTORY", "RESERVATION")}
readers = {}
if "SEARCH_AMQP_PASSWORD" in os.environ or "SEARCH_QUARANTINE_PASSWORD" in os.environ:
    readers = {
        "search_reader": (os.getenv("SEARCH_AMQP_PASSWORD"), r"^search\.flights\.v1$"),
        "search_quarantine": (os.getenv("SEARCH_QUARANTINE_PASSWORD"), r"^search\.flights\.v1\.dead$"),
    }
if "NOTIFICATION_AMQP_PASSWORD" in os.environ:
    readers["notification_reader"] = (os.environ["NOTIFICATION_AMQP_PASSWORD"], r"^notification\.reservations\.v1$")
secrets = [password, *publishers.values(), *(entry[0] for entry in readers.values())]
if (admin in {"search_reader", "search_quarantine", "notification_reader"} or admin in publishers or admin == "guest" or not admin or not vhost or
        len(set(secrets)) != len(secrets) or
        any(not value or value.startswith("replace") for value in [admin, *secrets])):
    sys.exit("Choose a provisioning identity and distinct, non-placeholder secrets.")
if endpoint.scheme == "https":
    client = HTTPSConnection
elif endpoint.scheme == "http" and endpoint.hostname in {"rabbitmq", "127.0.0.1", "localhost"}:
    client = HTTPConnection
else:
    sys.exit("Management requires HTTPS outside development and CI.")

token = base64.b64encode(f"{admin}:{password}".encode()).decode()
headers = {"Authorization": "Basic " + token, "Content-Type": "application/json"}


def request(method, path, data):
    # Never follow redirects or include broker response bodies in job logs.
    connection = client(endpoint.hostname, endpoint.port, timeout=20)
    try:
        connection.request(method, "/api/" + path, json.dumps(data), headers)
        response = connection.getresponse()
        if response.status not in (200, 201, 204):
            sys.exit(f"Provisioning failed on {path.split('/')[0]} (HTTP {response.status}).")
    finally:
        connection.close()


manifest = json.loads(Path(__file__).with_name("definitions.json").read_text())
manifest["vhosts"] = [{"name": vhost}]
for section in ("exchanges", "queues", "bindings", "policies"):
    for item in manifest[section]:
        item["vhost"] = vhost

request("POST", "definitions", manifest)
permissions = "permissions/" + quote(vhost, safe="") + "/"
request("PUT", permissions + quote(admin, safe=""), {"configure": ".*", "read": ".*", "write": ".*"})
for user, secret in publishers.items():
    request("PUT", "users/" + user, {"password": secret, "tags": ""})
    request("PUT", permissions + user, {"configure": "^$", "read": "^$", "write": r"^reservely\.events$"})
for user, (secret, pattern) in readers.items():
    request("PUT", "users/" + user, {"password": secret, "tags": ""})
    request("PUT", permissions + user, {"configure": "^$", "read": pattern, "write": "^$"})
print("Provisioned the RabbitMQ vhost, topology and service grants.")
