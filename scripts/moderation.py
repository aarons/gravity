"""Read Mega Crit's review for the exact Workshop content, without starting Steam."""

import hashlib
from http.client import HTTPSConnection, HTTPException
import json
import sys
import time

HOST = "modstatus.megacrit.com"
POLL_SECONDS = 30


def content_key(content):
    # Match Mega Crit's sts2-mod-uploader/src/ContentKey.cs, independent of Steam metadata.
    if not content.is_dir() or content.is_symlink():
        raise ValueError("Missing or linked Workshop content directory")
    files = {}
    for path in content.rglob("*"):
        if path.is_symlink():
            raise ValueError(f"Linked Workshop content: {path}")
        if path.is_file():
            files[path.relative_to(content).as_posix().encode("utf-8")] = path
    key = hashlib.sha256()
    for name, path in sorted(files.items()):
        data = path.read_bytes()
        key.update(len(name).to_bytes(8, "big"))
        key.update(name)
        key.update(len(data).to_bytes(8, "big"))
        key.update(hashlib.sha256(data).digest())
    return key.hexdigest()


def review_path(item, content):
    if item is None:
        raise ValueError("No Workshop item ID yet")
    return f"/v1/{item}-{content_key(content)}.json"


def status(item, content):
    path = review_path(item, content)
    print(f"https://{HOST}{path}", flush=True)
    return lookup(item, path)


def watch(item, path):
    print(f"https://{HOST}{path}")
    print(f"Checking moderation every {POLL_SECONDS}s. Ctrl+C stops monitoring.", flush=True)
    failures = 0
    try:
        while True:
            start = time.monotonic()
            print(time.strftime("[%H:%M:%S]"), end=" ", flush=True)
            result = lookup(item, path)
            sys.stdout.flush()
            if result in (0, 3):
                return result
            failures = failures + 1 if result == 5 else 0
            if failures >= 3:
                print("Monitoring stopped after three lookup errors. Decision unknown.", file=sys.stderr)
                return 5
            time.sleep(max(0, POLL_SECONDS - (time.monotonic() - start)))
    except KeyboardInterrupt:
        print("\nStopped monitoring. The Workshop submission is unchanged.")
        return 130


def lookup(item, path):
    connection = HTTPSConnection(HOST, timeout=10)
    try:
        connection.request("GET", path)
        response = connection.getresponse()
        if response.status == 404:
            print("No review recorded yet for this content.")
            return 4
        if response.status != 200:
            raise ValueError(f"HTTP {response.status}")
        body = response.read(4097)
        if len(body) > 4096:
            raise ValueError("Oversized review response")
        result = json.loads(body)
        if not isinstance(result, dict) or result.get("item") != item:
            raise ValueError("Unexpected Workshop item in response")
        rules = result.get("rules", [])
        if not isinstance(rules, list) or any(type(r) is not int or not 1 <= r <= 99 for r in rules):
            raise ValueError("Invalid rule numbers")
        state = result.get("state")
        if state == "approved":
            print("Approved.")
            return 0
        if state == "waiting":
            print("Waiting for review.")
            return 2
        if state == "not-approved":
            print("Rejected.")
            if rules:
                print("Workshop rules:", ", ".join(map(str, sorted(set(rules)))))
            print("https://megacrit.com/sts2-mod-rules/")
            return 3
        raise ValueError("Unknown review state")
    except (HTTPException, OSError, ValueError) as error:
        print(f"Moderation lookup failed: {error}", file=sys.stderr)
        return 5
    finally:
        connection.close()
