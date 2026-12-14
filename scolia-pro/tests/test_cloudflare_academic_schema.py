"""Fondation D1 du calendrier scolaire : données fictives, pas d'accès de production."""
from pathlib import Path
import sqlite3
import unittest

MIGRATIONS = Path(__file__).resolve().parents[1] / "deploy/cloudflare-central/migrations"
YEAR = "10000000-0000-4000-8000-000000000001"
OTHER = "10000000-0000-4000-8000-000000000002"
PERIOD = "20000000-0000-4000-8000-000000000001"


class AcademicCatalogD1Tests(unittest.TestCase):
    def setUp(self):
        self.db = sqlite3.connect(":memory:")
        self.db.execute("PRAGMA foreign_keys=ON")
        for migration in sorted(MIGRATIONS.glob("*.sql")):
            self.db.executescript(migration.read_text(encoding="utf-8"))
        for school in ("a", "b"):
            self.db.execute("INSERT INTO cloud_schools(id,display_name) VALUES(?,?)",
                            (school, "École fictive " + school))

    def tearDown(self):
        self.db.close()

    def year(self, school="a", id=YEAR, label="2026-2027", start="2026-09-01",
             end="2027-06-30", status="Open", current=1):
        self.db.execute(
            "INSERT INTO cloud_academic_years VALUES(?,?,?,?,?,?,?)",
            (school, id, label, start, end, status, current))

    def period(self, school="a", id=PERIOD, year=YEAR, order=1,
               month=9, calendar=2026, due="2026-10-06"):
        self.db.execute("INSERT INTO cloud_academic_periods VALUES(?,?,?,?,?,?,?,?)",
                        (school, id, year, order, "Septembre", month, calendar, due))

    def test_one_current_year_per_school(self):
        self.year()
        self.year(school="b")
        with self.assertRaises(sqlite3.IntegrityError):
            self.year(id=OTHER, label="2027-2028")
        self.year(id=OTHER, label="2027-2028", current=0)
        self.db.execute("UPDATE cloud_academic_years SET is_current=0 WHERE school_id='a'")
        self.db.execute("UPDATE cloud_academic_years SET is_current=1 WHERE school_id='a' AND id=?", (OTHER,))
        self.assertEqual(2, self.db.execute(
            "SELECT count(*) FROM cloud_academic_years WHERE is_current=1").fetchone()[0])

    def test_school_scope_and_unique_periods(self):
        self.year()
        with self.assertRaises(sqlite3.IntegrityError):
            self.period(school="b")
        self.period()
        with self.assertRaises(sqlite3.IntegrityError):
            self.period(id=OTHER, order=1, month=10)
        with self.assertRaises(sqlite3.IntegrityError):
            self.period(id=OTHER, order=2, month=9)
        self.year(school="b")
        self.period(school="b")

    def test_invalid_calendar_values_rejected(self):
        for values in ({"label": "2026-2028"}, {"start": "2026-02-30"},
                       {"end": "2025-06-30"}, {"status": "Unknown"}):
            with self.subTest(values=values), self.assertRaises(sqlite3.IntegrityError):
                self.year(**values)
        self.year()
        for values in ({"order": 13}, {"month": 0}, {"due": "2026-02-30"}):
            with self.subTest(values=values), self.assertRaises(sqlite3.IntegrityError):
                self.period(**values)
        self.period()
        self.assertEqual(1, self.db.execute("SELECT count(*) FROM cloud_academic_periods").fetchone()[0])


if __name__ == "__main__":
    unittest.main()
