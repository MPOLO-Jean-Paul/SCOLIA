import { getPlatformProxy } from "wrangler";
import { handleRequest } from "./src/index.mjs";
import { randomBytes, createHmac } from "node:crypto";
import assert from "node:assert/strict";
if (process.env.SCOLIA_TEMP_D1 !== process.cwd())
  throw Error("Exécuter test-catalog-local.sh");
const proxy = await getPlatformProxy();
const db = proxy.env.DB;
if (proxy.env.DB === undefined) throw Error("D1 locale absente");
const key = randomBytes(32);
function headers(school, device) {
  const now = Math.floor(Date.now() / 1000);
  const unsigned = [
    { alg: "HS256", typ: "JWT" },
    {
      aud: "scolia-api",
      iss: "scolia-central",
      school_id: school,
      sub: "u",
      device_id: device,
      permission_revision: 1,
      iat: now - 1,
      exp: now + 600,
    },
  ]
    .map((o) => Buffer.from(JSON.stringify(o)).toString("base64url"))
    .join(".");
  return {
    Authorization:
      "Bearer " +
      unsigned +
      "." +
      createHmac("sha256", key).update(unsigned).digest("base64url"),
  };
}
async function get(path, school = "a", device = "d1") {
  return handleRequest(
    new Request("https://central.example/v1/catalog/" + path, {
      headers: headers(school, device),
    }),
    { DB: db, SCOLIA_AUTH_HMAC_KEY: key.toString("base64url") },
  );
}
try {
  await db.batch(
    [
      "INSERT INTO cloud_schools(id,display_name) VALUES ('a','A'),('b','B')",
      "INSERT INTO cloud_users(school_id,id,login_normalized,role) SELECT id,'u','u','Secretariat' FROM cloud_schools",
      "INSERT INTO cloud_devices(school_id,id,user_id,approved_by) SELECT id,'d1','u','u' FROM cloud_schools",
      "INSERT INTO cloud_devices(school_id,id,user_id,approved_by) VALUES ('a','d2','u','u')",
      `WITH RECURSIVE nums(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM nums WHERE n<51)
  INSERT INTO cloud_academic_years SELECT 'a',printf('10000000-0000-4000-8000-%012d',n),printf('%d-%d',2000+n,2001+n),'2026-01-01','2026-12-31','Open',0 FROM nums`,
      `WITH RECURSIVE nums(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM nums WHERE n<101)
  INSERT INTO cloud_promotions(school_id,id,year_id,code,name,level,is_active)
  SELECT 'a',printf('20000000-0000-4000-8000-%012d',n),'10000000-0000-4000-8000-000000000001',printf('P%03d',n),'Test',1,1 FROM nums`,
    ].map((q) => db.prepare(q)),
  );
  const path = "academic-years?limit=50";
  const promos =
    "promotions?year_id=10000000-0000-4000-8000-000000000001&limit=100";
  for (const [url, field, count] of [
    [path, "years", 51],
    [promos, "promotions", 101],
  ]) {
    const [first, other] = await Promise.all([get(url), get(url, "b")]);
    assert.equal(first.status, 200);
    const data = await first.json();
    assert.equal(data.revision, 152);
    assert.equal((await other.json())[field].length, 0);
    const last = await (
      await get(url + "&after=" + data.next, "a", "d2")
    ).json();
    assert.equal(data.revision, last.revision);
    assert.equal(last.has_more, false);
    assert.equal(
      new Set([...data[field], ...last[field]].map((o) => o.id)).size,
      count,
    );
  }
  await db
    .prepare("UPDATE cloud_promotions SET name='Option' WHERE code='P003'")
    .run();
  assert.equal((await (await get(promos)).json()).revision, 153);
  await db
    .prepare(
      "UPDATE cloud_devices SET revoked_by='u',revoked_at=unixepoch() WHERE id='d2'",
    )
    .run();
  assert.equal((await get(path, "a", "d2")).status, 401);
  assert.equal((await get(path, "a", "d1")).status, 200);
  console.log("D1 local OK");
} finally {
  await proxy.dispose();
}
