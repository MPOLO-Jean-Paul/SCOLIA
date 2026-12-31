import copy
import tempfile
import unittest
import zipfile
from importlib.machinery import SourceFileLoader
from pathlib import Path
from types import SimpleNamespace

s = SourceFileLoader("store_submit", str(Path(__file__).with_name("store-submit.py"))).load_module()

class StoreGuards(unittest.TestCase):
    def setUp(self):
        self.app = {"id": s.PRODUCT, "packageIdentityName": s.NAME, "publisherName": s.PUBLISHER,
                    "lastPublishedApplicationSubmission": {"id": "123"}}
        self.prior = {"status": "Published", "pricing": {"priceId": "Free"}, "targetPublishMode": "Immediate",
                      "applicationPackages": [{"fileName": "old.msix", "version": "1.3.44.0", "architecture": "X64",
                        "fileStatus": "Uploaded", "minimumDirectXVersion": "None", "minimumSystemRam": "None"}],
                      "listings": {"fr-fr": {"baseListing": {"description": "Preserve"}}}}
        self.version = s.package_version("scolia-pro-v1.3.45")

    def test_newer_and_idempotent(self):
        self.assertTrue(s.preflight(self.app, self.prior, self.version))
        self.assertFalse(s.preflight(self.app, self.prior, (1,3,44,0)))
        with self.assertRaises(s.Refused):
            s.preflight(self.app, self.prior, (1,3,43,0))

    def test_wrong_app_and_pending(self):
        for change in ({"id": "wrong"}, {"publisherName": "wrong"}, {"packageIdentityName": "wrong"},
                       {"pendingApplicationSubmission": {"id":"999"}}):
            with self.assertRaises(s.Refused):
                s.preflight(self.app | change, self.prior, self.version)

    def test_pricing_and_multiple_architectures_refused(self):
        for change in ({"pricing":{"priceId":"Tier1"}}, {"pricing":{"priceId":"Free","marketSpecificPricings":{"US":"Tier1"}}},
                       {"targetPublishMode":"Manual"}, {"applicationPackages":self.prior["applicationPackages"]*2}):
            with self.assertRaises(s.Refused):
                s.preflight(self.app, self.prior | change, self.version)

    def test_replacement_preserves_metadata(self):
        draft = copy.deepcopy(self.prior) | {"id":"999", "status":"PendingCommit", "fileUploadUrl":"secret"}
        body = s.replacement(draft,self.prior,"new.msix")
        self.assertNotIn("fileUploadUrl",body)
        self.assertEqual(body["listings"],self.prior["listings"])
        self.assertEqual(body["pricing"],self.prior["pricing"])
        self.assertEqual(body["applicationPackages"][0]["fileStatus"],"PendingDelete")
        self.assertEqual(body["applicationPackages"][1]["fileStatus"],"PendingUpload")
        self.assertEqual(draft["applicationPackages"][0]["fileStatus"],"Uploaded")

    def test_unsafe_upload_urls(self):
        self.assertEqual(s.upload_url("https://productingestionbin1.blob.core.windows.net/ingestion/id?sig=secret"),
                         "https://productingestionbin1.blob.core.windows.net/ingestion/id?sig=secret")
        for bad in ("http://productingestionbin1.blob.core.windows.net/ingestion/id?x=1",
                    "https://blob.core.windows.net.evil.com/ingestion/id?x=1",
                    "https://productingestionbin1.blob.core.windows.net@evil.com/ingestion/id?x=1",
                    "https://productingestionbin1.blob.core.windows.net/other/id?x=1"):
            with self.assertRaises(s.Refused):
                s.upload_url(bad)

    def test_manifest_and_checksum(self):
        import hashlib
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/"SCOLIA_Pro_Client_1.3.45.0_Store_x64.msix"
            checksum = path.with_suffix(".msix.sha256")
            def make(publisher=s.PUBLISHER, server=False):
                with zipfile.ZipFile(path,"w") as z:
                    z.writestr("AppxManifest.xml",f'<Package xmlns="{s.NS["p"]}"><Identity Name="{s.NAME}" Publisher="{publisher}" Version="1.3.45.0" ProcessorArchitecture="x64"/><Applications><Application Id="ScoliaPro" Executable="SCOLIA.exe"/></Applications></Package>')
                    if server:
                        z.writestr("SCOLIA-Serveur.exe","bad")
                checksum.write_text(f"{hashlib.sha256(path.read_bytes()).hexdigest()}  {path.name}\n")
            make()
            self.assertEqual(len(s.verify_package(path,"scolia-pro-v1.3.45",checksum)),64)
            checksum.write_text("wrong")
            with self.assertRaises(s.Refused):
                s.verify_package(path,"scolia-pro-v1.3.45",checksum)
            make("CN=Wrong")
            with self.assertRaises(s.Refused):
                s.verify_package(path,"scolia-pro-v1.3.45",checksum)
            make(server=True)
            with self.assertRaises(s.Refused):
                s.verify_package(path,"scolia-pro-v1.3.45",checksum)

    def test_dry_run_and_idempotence_never_write(self):
        calls = []
        def api(path="", method="GET", body=None):
            calls.append((path, method))
            self.assertEqual(method,"GET")
            return self.app if not path else self.prior
        store = SimpleNamespace(api=api)
        s.publish(store,Path("dummy"),self.version,False)
        s.publish(store,Path("dummy"),(1,3,44,0),True)
        self.assertEqual(len(calls),4)

    def test_submit_order_and_no_overwrite(self):
        calls = []
        prior = self.prior
        draft = copy.deepcopy(prior) | {"id":"999","status":"PendingCommit",
            "fileUploadUrl":"https://productingestionbin1.blob.core.windows.net/ingestion/id?sig=secret"}
        def api(path="", method="GET", body=None):
            calls.append((method,path))
            if path == "":
                return self.app
            if path == "/submissions/123":
                return prior
            if (method,path) == ("POST","/submissions"):
                return draft
            if (method,path) == ("PUT","/submissions/999"):
                self.assertEqual(body["listings"],prior["listings"])
                return {}
            if (method,path) == ("POST","/submissions/999/commit"):
                return {}
            if path == "/submissions/999/status":
                return {"status":"Published"}
            raise AssertionError(f"Unexpected API call: {method} {path}")
        def upload(url,data):
            calls.append(("UPLOAD","blob"))
            self.assertTrue(zipfile.is_zipfile(__import__("io").BytesIO(data)))
        store = SimpleNamespace(api=api,upload=upload)
        with tempfile.TemporaryDirectory() as directory:
            path = Path(directory)/"new.msix"
            path.write_bytes(b"example")
            s.publish(store,path,self.version,True)
            self.assertEqual(calls,[("GET",""),("GET","/submissions/123"),("GET",""),
                ("POST","/submissions"),("PUT","/submissions/999"),("UPLOAD","blob"),
                ("POST","/submissions/999/commit"),("GET","/submissions/999/status")])
            calls.clear()
            self.app["pendingApplicationSubmission"] = {"id":"1234"}
            with self.assertRaises(s.Refused):
                s.publish(store,path,self.version,True)
            self.assertTrue(all(method=="GET" for method,_ in calls))

    def test_reject_console_preview_and_invalid_tags(self):
        for tag in ("scolia-console-v1.2.0","scolia-pro-v1.3.45-beta","v1.3.45","scolia-pro-v100000.1.2"):
            with self.assertRaises(s.Refused):
                s.package_version(tag)

if __name__ == "__main__":
    unittest.main()
