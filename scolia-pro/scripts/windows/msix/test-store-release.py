import copy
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
        self.jobs = [{"name":"Publier Android officiel et Windows uniquement si signé","conclusion":"success"}]
    def get(self,path):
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
