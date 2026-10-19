"""Remove only installer binaries/receipts that predate the user's deletion request.

Without --delete this prints the inventory. Release tags, ZIP distributions,
source code, workflow runs and unrelated artifacts are never deleted.
"""
import argparse
import datetime as dt
import json
import os
import re
import urllib.error
import urllib.request


CUTOFF = dt.datetime.fromisoformat("2026-10-19T05:50:24+00:00")
ASSET = re.compile(r"PackLabelling-v[0-9]+\.[0-9]+\.[0-9]+-Setup-x64\.exe(?:\.(?:sha256|build\.json))?\Z")
ARTIFACTS = {"PackLabelling-Offline-Installer", "PackLabelling-Offline-Installer-Validated"}


def previous(item):
    return dt.datetime.fromisoformat(item["created_at"].replace("Z", "+00:00")) <= CUTOFF


def installer_asset(item):
    return ASSET.fullmatch(item["name"]) is not None and previous(item)


def installer_artifact(item):
    return item["name"] in ARTIFACTS and not item["expired"] and previous(item)


def api(repo, token, path, method="GET"):
    request = urllib.request.Request(
        "https://api.github.com/repos/" + repo + "/" + path,
        method=method,
        headers={"Authorization": "Bearer " + token, "Accept": "application/vnd.github+json", "X-GitHub-Api-Version": "2022-11-28"},
    )
    try:
        with urllib.request.urlopen(request, timeout=60) as response:
            data = response.read()
            return json.loads(data) if data else None
    except urllib.error.HTTPError as error:
        if method == "DELETE" and error.code == 404:
            return None  # Idempotent rerun after an already deleted item.
        raise RuntimeError(f"GitHub {method} {path}: HTTP {error.code}") from None


def pages(repo, token, path, key=None):
    rows = []
    page = 1
    while True:
        result = api(repo, token, f"{path}?per_page=100&page={page}")
        items = result[key] if key else result
        rows.extend(items)
        if len(items) < 100:
            return rows
        page += 1


def inventory(repo, token):
    selected = []
    for release in pages(repo, token, "releases"):
        for asset in pages(repo, token, f"releases/{release['id']}/assets"):
            if installer_asset(asset):
                selected.append({"kind": "release-asset", "id": asset["id"], "name": asset["name"], "release": release["tag_name"], "path": f"releases/assets/{asset['id']}"})
    for artifact in pages(repo, token, "actions/artifacts", "artifacts"):
        if installer_artifact(artifact):
            selected.append({"kind": "workflow-artifact", "id": artifact["id"], "name": artifact["name"], "path": f"actions/artifacts/{artifact['id']}"})
    return selected


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("--delete", action="store_true")
    args = parser.parse_args()
    repo = os.environ["GITHUB_REPOSITORY"]
    if repo != "paul62/PackLabelling-CSharp":
        raise RuntimeError("This deletion request applies only to paul62/PackLabelling-CSharp.")
    token = os.environ["GH_TOKEN"]
    items = inventory(repo, token)
    print(json.dumps({"cutoff": CUTOFF.isoformat(), "installers": items}, indent=2))
    if not args.delete:
        return
    for item in items:
        api(repo, token, item["path"], "DELETE")
        print(f"Deleted {item['kind']} {item['id']}: {item['name']}")
    remaining = inventory(repo, token)
    if remaining:
        raise RuntimeError("Installer files still exist: " + json.dumps(remaining))
    receipt = {"deleted": items, "remaining": [], "cutoff": CUTOFF.isoformat(), "verified": True}
    print(json.dumps(receipt, indent=2))
    if os.environ.get("GITHUB_STEP_SUMMARY"):
        with open(os.environ["GITHUB_STEP_SUMMARY"], "a", encoding="utf-8") as summary:
            summary.write(f"Removed {len(items)} previous installer assets/artifacts. Verified: no matching files remain.\n")


if __name__ == "__main__":
    main()
