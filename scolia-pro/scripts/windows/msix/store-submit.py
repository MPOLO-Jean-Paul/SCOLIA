#!/usr/bin/env python3
"""Submit an approved SCOLIA Store MSIX without touching existing drafts."""
import argparse
import copy
import hashlib
import json
import os
import re
import sys
import time
import urllib.error
import urllib.parse
import urllib.request
import uuid
import zipfile
import xml.etree.ElementTree as ET
from pathlib import Path

PRODUCT = "9P5JGM45F8MT"
NAME = "JP-Services.SCOLIAPro"
PUBLISHER = "CN=6C5CF732-4B43-4331-AEA0-C2C356776955"
BASE = "https://manage.devcenter.microsoft.com/v1.0/my/applications/" + PRODUCT
NS = {"p": "http://schemas.microsoft.com/appx/manifest/foundation/windows10"}
TERMINAL_FAILURE = {"Canceled", "CommitFailed", "PublishFailed", "PreProcessingFailed",
                    "CertificationFailed", "ReleaseFailed"}
class Refused(Exception):
    pass

def version(s):
    if not isinstance(s, str) or not re.fullmatch(r"\d+\.\d+\.\d+\.\d+", s):
        raise Refused("Invalid Store version")
    v = tuple(map(int, s.split(".")))
    if any(x > 65535 for x in v):
        raise Refused("Store version component exceeds limit")
    return v

def package_version(tag):
    if not re.fullmatch(r"scolia-pro-v\d+\.\d+\.\d+", tag):
        raise Refused("Tag is not an official SCOLIA Pro version")
    return version(tag.removeprefix("scolia-pro-v") + ".0")

def verify_package(path, tag, checksum):
    expected = ".".join(map(str, package_version(tag)))
    if path.name != f"SCOLIA_Pro_Client_{expected}_Store_x64.msix":
        raise Refused("Unexpected package filename")
    with path.open("rb") as data:
        digest = hashlib.file_digest(data, "sha256").hexdigest()
    if checksum.read_text(encoding="ascii").strip() != f"{digest}  {path.name}":
        raise Refused("MSIX checksum mismatch")
    with zipfile.ZipFile(path) as z:
        names = z.namelist()
        if len(names) != len(set(names)) or any(n.lower().endswith("scolia-serveur.exe") for n in names):
            raise Refused("Duplicate archive entry or server embedded")
        root = ET.fromstring(z.read("AppxManifest.xml"))
        identity = root.find("p:Identity", NS)
        if identity is None or any(identity.get(k) != v for k, v in {
                "Name": NAME, "Publisher": PUBLISHER, "Version": expected,
                "ProcessorArchitecture": "x64"}.items()):
            raise Refused("Package identity, publisher, version or architecture mismatch")
        apps = root.findall("p:Applications/p:Application", NS)
        if len(apps) != 1 or apps[0].get("Id") != "ScoliaPro" or apps[0].get("Executable") != "SCOLIA.exe":
            raise Refused("Unexpected application entry point")
        if any(el.tag.rsplit("}", 1)[-1].lower() == "service" or
               el.get("Name", "").lower() in {"packagedservices", "localsystemservices"}
               for el in root.iter()):
            raise Refused("Service capability in client package")
    return digest

def preflight(app, published, desired):
    if (app.get("id"), app.get("packageIdentityName"), app.get("publisherName")) != (PRODUCT, NAME, PUBLISHER):
        raise Refused("Partner Center app identity mismatch")
    if app.get("pendingApplicationSubmission"):
        raise Refused("A submission already exists; do not overwrite or delete it")
    if not app.get("lastPublishedApplicationSubmission", {}).get("id"):
        raise Refused("First publication must be completed in Partner Center")
    if published.get("status") != "Published":
        raise Refused("Last submission is not published")
    pricing = published.get("pricing", {})
    if pricing.get("priceId") != "Free" or any(v != "Free" for v in (pricing.get("marketSpecificPricings") or {}).values()):
        raise Refused("Non-free or unrecognized pricing")
    if published.get("targetPublishMode") != "Immediate":
        raise Refused("Publication mode is not Immediate; preserve existing policy")
    packages = published.get("applicationPackages", [])
    # Only the known client x64 product is supported. No removal of other architectures.
    if (len(packages) != 1 or packages[0].get("architecture", "").lower() != "x64"
            or packages[0].get("fileStatus") != "Uploaded"):
        raise Refused("Unexpected package inventory; manual review needed")
    current = version(packages[0].get("version"))
    if desired < current:
        raise Refused("Downgrade forbidden")
    return desired > current

def replacement(draft, prior, filename):
    if draft.get("status") != "PendingCommit":
        raise Refused("New draft is not editable")
    old = draft.get("applicationPackages", [])
    p = prior["applicationPackages"][0]
    if len(old) != 1 or any(old[0].get(k) != p.get(k) for k in
            ("fileName", "version", "architecture", "minimumDirectXVersion", "minimumSystemRam")):
        raise Refused("Cloned package inventory changed")
    # Preserve all listing, audience, price, publication policy and other metadata.
    # Only change package status and append one MSIX; never delete an existing submission.
    result = copy.deepcopy(draft)
    for read_only in ("id", "status", "statusDetails", "fileUploadUrl", "friendlyName"):
        result.pop(read_only, None)
    result["applicationPackages"][0]["fileStatus"] = "PendingDelete"
    result["applicationPackages"].append({
        "fileName": filename, "fileStatus": "PendingUpload",
        "minimumDirectXVersion": p.get("minimumDirectXVersion", "None"),
        "minimumSystemRam": p.get("minimumSystemRam", "None")
    })
    return result

def upload_url(s):
    parsed = urllib.parse.urlsplit(s)
    if (parsed.scheme != "https" or not parsed.hostname or
        not re.fullmatch(r"[a-z0-9]+\.blob\.core\.windows\.net", parsed.hostname)
        or parsed.username or parsed.password or parsed.port not in (None, 443)
        or not parsed.path.startswith("/ingestion/") or not parsed.query or parsed.fragment):
        raise Refused("Invalid Microsoft Azure upload endpoint")
    return s

class NoRedirect(urllib.request.HTTPRedirectHandler):
    def redirect_request(self, req, fp, code, msg, headers, newurl):
        return None

class Store:
    def __init__(self):
        self.opener = urllib.request.build_opener(NoRedirect())
        self.token = None

    def send(self, url, method="GET", headers=None, data=None, parse=True):
        req = urllib.request.Request(url, data=data, headers=headers or {}, method=method)
        try:
            with self.opener.open(req, timeout=180) as response:
                return json.load(response) if parse else None
        except urllib.error.HTTPError as exc:
            # Never log the response body, access token, request URL or SAS signature.
            raise Refused(f"Microsoft request failed (HTTP {exc.code}); review Partner Center") from None
        except Exception:
            raise Refused("Microsoft request/response failed; check status before retrying") from None

    def authenticate(self):
        tenant = os.environ.get("AZURE_AD_TENANT_ID", "")
        client = os.environ.get("AZURE_AD_APPLICATION_CLIENT_ID", "")
        secret = os.environ.get("AZURE_AD_APPLICATION_SECRET", "")
        try:
            uuid.UUID(tenant); uuid.UUID(client)
        except ValueError:
            raise Refused("Tenant or Client ID not configured") from None
        if not secret:
            raise Refused("Client secret not configured")
        raw = urllib.parse.urlencode({"grant_type": "client_credentials", "client_id": client,
            "client_secret": secret, "resource": "https://manage.devcenter.microsoft.com"}).encode()
        response = self.send(f"https://login.microsoftonline.com/{tenant}/oauth2/token", "POST",
            {"Content-Type": "application/x-www-form-urlencoded"}, raw)
        self.token = response.get("access_token")
        if not self.token:
            raise Refused("No Microsoft access token")

    def api(self, suffix="", method="GET", body=None):
        headers = {"Authorization": "Bearer " + self.token, "Accept": "application/json"}
        raw = None if body is None else json.dumps(body).encode()
        if raw is not None:
            headers["Content-Type"] = "application/json"
        return self.send(BASE + suffix, method, headers, raw)

    def upload(self, url, data):
        self.send(upload_url(url), "PUT", {"x-ms-blob-type": "BlockBlob",
            "x-ms-version": "2021-12-02", "Content-Type": "application/zip"}, data, False)

def submission_path(id_):
    if not isinstance(id_, str) or not re.fullmatch(r"\d+", id_):
        raise Refused("Invalid submission ID")
    return "/submissions/" + id_

def publish(store, path, desired, submit):
    app = store.api()
    prior_id = app.get("lastPublishedApplicationSubmission", {}).get("id")
    if not prior_id:
        raise Refused("First publication not confirmed")
    prior = store.api(submission_path(prior_id))
    if not preflight(app, prior, desired):
        print("Already published: no new submission.")
        return
    print("Partner Center identity and new Store version verified.")
    if not submit:
        print("Read-only preflight; no submission created.")
        return
    # Recheck pending before mutation, without touching anyone else's draft.
    current_app = store.api()
    if current_app.get("pendingApplicationSubmission") or current_app.get("lastPublishedApplicationSubmission") != app.get("lastPublishedApplicationSubmission"):
        raise Refused("Store state changed during preflight")
    draft = store.api("/submissions", "POST")
    id_ = draft.get("id")
    where = submission_path(id_)
    print(f"New draft created: {id_}. Do not edit it in Partner Center while API workflow is active.")
    try:
        sas = upload_url(draft.get("fileUploadUrl", ""))
        body = replacement(draft, prior, path.name)
        # Clone must preserve known price and policy.
        if draft.get("pricing") != prior.get("pricing") or draft.get("targetPublishMode") != prior.get("targetPublishMode"):
            raise Refused("Cloned price or publication policy mismatch")
        store.api(where, "PUT", body)
        import io
        buffer = io.BytesIO()
        with zipfile.ZipFile(buffer, "w", compression=zipfile.ZIP_STORED) as z:
            z.write(path, arcname=path.name)
        store.upload(sas, buffer.getvalue())
        store.api(where + "/commit", "POST")
        print(f"Submission committed: {id_}. Microsoft certification pending.")
        # Bounded polling; certification can take several days. Never equate commit with published.
        for _ in range(20):
            status = store.api(where + "/status").get("status")
            if status == "Published":
                print(f"Published by Microsoft: {id_}")
                return
            if status in TERMINAL_FAILURE:
                raise Refused(f"Microsoft reported {status} for submission {id_}")
            if status not in {"PendingCommit", "CommitStarted", "PendingPublication", "Publishing",
                              "PreProcessing", "Certification", "Release"}:
                raise Refused(f"Unknown certification state for submission {id_}; check Partner Center")
            print(f"Microsoft certification status: {status}")
            time.sleep(30)
        print(f"Certification still pending for {id_}; monitor Partner Center, do not submit again.")
    except Refused:
        print(f"Existing draft/submission {id_} retained; check its status before any action.")
        raise

def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--tag", required=True)
    parser.add_argument("--package", type=Path)
    parser.add_argument("--checksum", type=Path)
    parser.add_argument("--check-only", action="store_true")
    parser.add_argument("--submit", action="store_true")
    args = parser.parse_args()
    try:
        if os.environ.get("STORE_PRODUCT_ID") != PRODUCT:
            raise Refused("Store product must be explicitly configured")
        desired = package_version(args.tag)
        if (args.submit or args.check_only) and os.environ.get("SCOLIA_STORE_AUTO_SUBMIT") != "true":
            raise Refused("Automatic Store publication is not enabled by the owner")
        store = Store()
        store.authenticate()
        if args.check_only:
            app = store.api()
            if (app.get("id"), app.get("packageIdentityName"), app.get("publisherName")) != (PRODUCT, NAME, PUBLISHER):
                raise Refused("Partner Center app identity mismatch")
            if app.get("pendingApplicationSubmission"):
                pending = app["pendingApplicationSubmission"].get("id")
                state = store.api(submission_path(pending) + "/status").get("status")
                if state in TERMINAL_FAILURE:
                    raise Refused(f"Existing submission {pending} reports {state}; manual review, no overwrite")
                known_states = {"PendingCommit", "CommitStarted", "PendingPublication", "Publishing", "PreProcessing", "Certification", "Release", "Published"}
                print(f"Existing submission {pending}, status {state if state in known_states else 'Unknown'}; no new draft.")
                ready = False
            else:
                prior_id = app.get("lastPublishedApplicationSubmission", {}).get("id")
                if not prior_id:
                    raise Refused("First publication not confirmed")
                ready = preflight(app, store.api(submission_path(prior_id)), desired)
            with open(os.environ["GITHUB_OUTPUT"], "a", encoding="utf-8") as out:
                out.write(f"ready={str(ready).lower()}\n")
            return 0
        if not args.package or not args.checksum:
            raise Refused("Package and checksum required")
        verify_package(args.package, args.tag, args.checksum)
        publish(store, args.package, desired, args.submit)
        return 0
    except (Refused, OSError, ValueError, zipfile.BadZipFile, ET.ParseError) as exc:
        print(str(exc) if isinstance(exc, Refused) else "Package or configuration validation failed", file=sys.stderr)
        return 1

if __name__ == "__main__":
    sys.exit(main())
