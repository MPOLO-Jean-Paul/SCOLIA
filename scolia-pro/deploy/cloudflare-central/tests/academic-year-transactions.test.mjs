import { test } from "node:test";
import assert from "node:assert/strict";
import { DatabaseSync } from "node:sqlite";
import { readdirSync, readFileSync } from "node:fs";

test("une annulation de l’accusé annule l’année, les mois et la révision", () => {
  const db = new DatabaseSync(":memory:");
  try {
    const migrations = new URL("../migrations/", import.meta.url);
    for (const file of readdirSync(migrations).filter(file => file.endsWith(".sql")).sort())
      db.exec(readFileSync(new URL(file, migrations), "utf8"));

    db.exec(`
      INSERT INTO cloud_schools(id,display_name) VALUES ('school','École fictive');
      INSERT INTO cloud_users(school_id,id,login_normalized,role,must_change_password)
        VALUES ('school','user','USER','Direction',0);
      INSERT INTO cloud_devices(school_id,id,user_id,approved_by)
        VALUES ('school','device','user','user');
      INSERT INTO cloud_operations(school_id,operation_id,actor_user_id,device_id,operation_kind,request_sha256)
        VALUES ('school','50000000-0000-4000-8000-000000000001','user','device','section_upsert',printf('%064d',0));
    `);
    const create = db.prepare(
      "INSERT INTO cloud_academic_year_creations VALUES ('school',?,'user','device','2053-2054',12,2,28,printf('%064d',1))"
    );
    assert.throws(() => create.run("50000000-0000-4000-8000-000000000001"), /UNIQUE constraint failed/);
    for (const table of ["cloud_academic_years", "cloud_academic_periods", "cloud_catalog_revisions",
      "cloud_change_log", "cloud_academic_year_creations"]) {
      assert.equal(db.prepare(`SELECT count(*) AS n FROM ${table}`).get().n, 0);
    }

    const id = "50000000-0000-4000-8000-000000000002";
    create.run(id);
    assert.equal(db.prepare("SELECT revision FROM cloud_catalog_revisions WHERE school_id='school'").get().revision, 4);
    assert.equal(db.prepare("SELECT outcome FROM cloud_operations WHERE operation_id=?").get(id).outcome, "applied");
    assert.equal(db.prepare("SELECT entity_id FROM cloud_change_log WHERE operation_id=?").get(id).entity_id, id);
    assert.deepEqual(db.prepare("SELECT due_date FROM cloud_academic_periods ORDER BY period_order").all().map(row => row.due_date),
      ["2054-01-29", "2054-03-01", "2054-03-29"]);
    assert.deepEqual(db.prepare("PRAGMA foreign_key_check").all(), []);
  } finally { db.close(); }
});
