"""Contraintes des promotions centrales : aucun dossier personnel ni frais."""
from pathlib import Path
import sqlite3
import unittest

MIGRATIONS = Path(__file__).resolve().parents[1] / "deploy/cloudflare-central/migrations"
YEAR = "10000000-0000-4000-8000-000000000001"
OTHER_YEAR = "10000000-0000-4000-8000-000000000002"
PROMOTION = "20000000-0000-4000-8000-000000000001"
OTHER = "20000000-0000-4000-8000-000000000002"

class PromotionCatalogD1Tests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        self.db.execute("PRAGMA foreign_keys=ON")
        for migration in sorted(MIGRATIONS.glob("*.sql")):
            self.db.executescript(migration.read_text(encoding="utf-8"))
        for school in ("a", "b"):
            self.db.execute("INSERT INTO cloud_schools(id,display_name) VALUES(?,?)",
                            (school, "École fictive " + school))
        self.db.execute("INSERT INTO cloud_academic_years VALUES(?,?,?,?,?,?,?)",
                        ("a", YEAR, "2026-2027", "2026-09-01", "2027-06-30", "Open", 1))
        self.db.execute("INSERT INTO cloud_academic_years VALUES(?,?,?,?,?,?,?)",
                        ("b", OTHER_YEAR, "2026-2027", "2026-09-01", "2027-06-30", "Open", 1))
        self.db.execute("INSERT INTO cloud_sections VALUES(?,?,?,?,?,?)",
                        ("b", "section-b", "INF", "Infirmier", 1, 1))

    def tearDown(self):
        self.db.close()

    def put(self, school="a", id=PROMOTION, year=YEAR, section=None, code="INF1", capacity=30):
        self.db.execute("""INSERT INTO cloud_promotions
            (school_id,id,year_id,section_id,code,name,level,capacity,is_active)
            VALUES(?,?,?,?,?,?,?,?,?)""",
            (school,id,year,section,code,"Première infirmière",1,capacity,1))

    def test_isolation_year_and_section(self):
        with self.assertRaises(sqlite3.IntegrityError):
            self.put(school="b", year=YEAR)
        with self.assertRaises(sqlite3.IntegrityError):
            self.put(section="section-b")
        self.put()
        self.put(school="b", year=OTHER_YEAR, section="section-b")
        self.assertEqual(2, self.db.execute("SELECT count(*) FROM cloud_promotions").fetchone()[0])

    def test_unique_code_per_year_and_valid_capacity(self):
        self.put()
        with self.assertRaises(sqlite3.IntegrityError):
            self.put(id=OTHER)
        for invalid in ("inf2","ABC","ABCDE","A-B2"):
            with self.subTest(code=invalid), self.assertRaises(sqlite3.IntegrityError):
                self.put(id=OTHER, code=invalid)
        with self.assertRaises(sqlite3.IntegrityError):
            self.put(id=OTHER, code="INF2", capacity=0)
        self.put(id=OTHER, code="INF2", capacity=None)
        self.assertEqual(2, self.db.execute("SELECT count(*) FROM cloud_promotions").fetchone()[0])

if __name__ == "__main__":
    unittest.main()
