import { test } from "node:test";
import assert from "node:assert/strict";
import { DatabaseSync } from "node:sqlite";
import { readdirSync, readFileSync } from "node:fs";

test("révision locale par école, migration, renommage, annulation et suppression", () => {
  const db = new DatabaseSync(":memory:");
  const dir = new URL("../migrations/", import.meta.url);
  const migrate = file => db.exec(readFileSync(new URL(file, dir), "utf8"));
  for (const file of readdirSync(dir).sort().filter(f => /^000[1-7]_.*sql$/.test(f))) migrate(file);
  db.exec(`INSERT INTO cloud_schools(id,display_name) VALUES ('a','A'),('b','B');
    INSERT INTO cloud_sections VALUES ('a','s','AB','Section',1,1);`);
  migrate("0008_catalog_revisions.sql");
  const revision = school => db.prepare("SELECT revision FROM cloud_catalog_revisions WHERE school_id=?")
    .get(school)?.revision ?? 0;
  assert.equal(revision("a"), 0);
  db.exec("UPDATE cloud_sections SET name='Option' WHERE school_id='a'");
  assert.equal(revision("a"), 1);
  db.exec("BEGIN; DELETE FROM cloud_sections; ROLLBACK;");
  assert.equal(revision("a"), 1);
  db.exec("UPDATE cloud_sections SET school_id='b'");
  assert.equal(revision("a"), 2);
  assert.equal(revision("b"), 1);
  db.exec("DELETE FROM cloud_sections");
  assert.equal(revision("b"), 2);
  db.exec(`INSERT INTO cloud_academic_years VALUES
    ('a','10000000-0000-4000-8000-000000000001','2026-2027','2026-09-01','2027-06-30','Open',1);
    INSERT INTO cloud_promotions(school_id,id,year_id,code,name,level,is_active)
      SELECT school_id,id,id,'INF1','Première',1,1 FROM cloud_academic_years;`);
  assert.equal(revision("a"), 4);
  assert.equal(revision("b"), 2);
  assert.deepEqual(db.prepare("PRAGMA foreign_key_check").all(), []);
  db.close();
});
