import base64
import json
import unittest
from pathlib import Path
from importlib.machinery import SourceFileLoader
r = SourceFileLoader("store_release",str(Path(__file__).with_name("store-release.py"))).load_module()
class ReleaseProof(unittest.TestCase):
    def setUp(self):
        self.sha = "a"*40
        self.tip = "b"*40
        self.tag = "scolia-pro-v1.3.45"
        self.rel = {"tag_name":self.tag,"draft":False,"prerelease":False,"published_at":"2026-12-25",
                    "target_commitish":self.sha,"author":{"login":"github-actions[bot]"},
                    "assets":[{"name":"SCOLIA_Pro_1.3.45_Android.apk","state":"uploaded","digest":"sha256:"+"c"*64}]}
        self.releases = [self.rel, self.rel | {"tag_name":"scolia-console-v9.9.9"},
                         self.rel | {"tag_name":"scolia-pro-v9.9.9","prerelease":True}]
        self.compare = {"status":"ahead", "merge_base_commit":{"sha":self.sha}}
        self.tagged = {"object":{"type":"commit","sha":self.sha}}
        self.run = {"id":5,"head_sha":self.sha,"head_branch":r.OFFICIAL,"event":"push"}
        self.project = "scolia-pro/src/Scolia.Bureau/Scolia.Bureau.csproj"
        self.marker = "scolia-pro/docs/WINDOWS_STORE_APPROVED_1.3.45.json"
        self.paths = ["scolia-pro/scripts/windows/msix/" + name for name in ("pack-client.ps1", "test-client.ps1", "test-server.py", "AppxManifest.xml")] + [self.project, self.marker]
        self.project_xml = '<Project><PropertyGroup Condition="ScoliaStoreBuild"><DefineConstants>$(DefineConstants);SCOLIA_STORE</DefineConstants></PropertyGroup></Project>'
        self.approval = {"version":"1.3.45.0", "productId":"9P5JGM45F8MT", "channel":"windows-store-client"}
        self.jobs = [{"name":"Publier Android officiel et Windows uniquement si signé","conclusion":"success"}]
    def get(self,path):
        if "/git/trees/" in path:
            return {"truncated":False,"tree":[{"path":p,"type":"blob","sha":str(i)} for i,p in enumerate(self.paths)]}
        if "/git/blobs/" in path:
            p = self.paths[int(path.rsplit("/",1)[1])]
            value = json.dumps(self.approval) if p == self.marker else self.project_xml
            return {"encoding":"base64","content":base64.b64encode(value.encode()).decode()}
        if "/releases?" in path: return self.releases
        if "/git/ref/tags/" in path: return self.tagged
        if "/branches/" in path: return {"commit":{"sha":self.tip}}
        if "/compare/" in path: return self.compare
        if "/actions/workflows/" in path: return {"workflow_runs":[self.run]}
        if "/actions/runs/" in path: return {"jobs":self.jobs}
        raise AssertionError(path)
    def test_stable_minimum_and_exact_source(self):
        self.assertEqual(r.resolve(self.get,"1.3.45"), (self.tag,self.sha))
        self.assertIsNone(r.resolve(self.get,"1.3.46"))
        with self.assertRaises(r.Refused):
            r.resolve(self.get,"")
    def test_missing_packaging_or_approval_skips_before_store_access(self):
        self.paths.remove(self.marker)
        self.assertIsNone(r.resolve(self.get,"1.3.45"))
        self.paths.append(self.marker)
        self.paths.remove("scolia-pro/scripts/windows/msix/pack-client.ps1")
        self.assertIsNone(r.resolve(self.get,"1.3.45"))
    def test_incorrect_approval_and_missing_store_build_marker_refused(self):
        self.approval["version"] = "1.3.44.0"
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
        self.approval["version"] = "1.3.45.0"
        self.project_xml = "<Project/>"
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
    def test_manual_release_and_moved_tag_refused(self):
        self.rel["author"]["login"] = "human"
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
        self.rel["author"]["login"] = "github-actions[bot]"
        self.tagged["object"]["sha"] = self.tip
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
    def test_unrelated_commit_refused(self):
        self.compare["merge_base_commit"]["sha"] = self.tip
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
    def test_no_official_asset_and_failed_job(self):
        self.rel["assets"][0]["digest"] = None
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
        self.rel["assets"][0]["digest"] = "sha256:"+"c"*64
        self.jobs[0]["conclusion"] = "failure"
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
    def test_other_pr_branch_refused(self):
        self.run["event"] = "pull_request"
        self.run["head_branch"] = "untrusted"
        with self.assertRaises(r.Refused): r.resolve(self.get,"1.3.45")
if __name__=="__main__":
    unittest.main()
