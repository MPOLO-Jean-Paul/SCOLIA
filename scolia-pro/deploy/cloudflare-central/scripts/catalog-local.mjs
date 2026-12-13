import { getPlatformProxy } from "wrangler";
import { handleRequest } from "./src/index.mjs";
import { randomBytes, pbkdf2Sync } from "node:crypto";
import assert from "node:assert/strict";
if (process.env.SCOLIA_TEMP_D1 !== process.cwd())
  throw Error("Exécuter test-catalog-local.sh");
const proxy = await getPlatformProxy();
const db = proxy.env.DB;
if (proxy.env.DB === undefined) throw Error("D1 locale absente");
const key = randomBytes(32);
const limiter = { limit: async () => ({ success: true }) };
const env = {
  DB: db,
  SCOLIA_AUTH_HMAC_KEY: key.toString("base64url"),
  SCOLIA_LOGIN_RATE_LIMITER: limiter,
  SCOLIA_LOGIN_SOURCE_LIMITER: limiter,
};
const password = "Mot-de-passe-de-recette!";
const salt = randomBytes(16);
const format = Buffer.alloc(13);
format[0] = 1;
format.writeUInt32BE(2, 1);
format.writeUInt32BE(100_000, 5);
format.writeUInt32BE(salt.length, 9);
const hash = Buffer.concat([
  format,
  salt,
  pbkdf2Sync(password, salt, 100_000, 32, "sha512"),
]).toString("base64");
const tokens = new Map();
async function call(
  path,
  { school = "a", device = "d1", body, authenticate = true } = {},
) {
  const headers = authenticate
    ? { Authorization: "Bearer " + tokens.get(school + device) }
    : {};
  return handleRequest(
    new Request("https://central.example/v1/" + path, {
      headers,
      method: body === undefined ? "GET" : "POST",
      body: body === undefined ? undefined : JSON.stringify(body),
    }),
    env,
  );
}

async function registerDevice(school, device) {
  const pair = await crypto.subtle.generateKey(
    { name: "ECDSA", namedCurve: "P-256" },
    true,
    ["sign", "verify"],
  );
  const { kty, crv, x, y } = await crypto.subtle.exportKey(
    "jwk",
    pair.publicKey,
  );
  const publicKey = JSON.stringify({ kty, crv, x, y });
  await db
    .prepare(
      "INSERT INTO cloud_devices(school_id,id,user_id,approved_by,public_key_jwk) VALUES (?,?,'u','u',?)",
    )
    .bind(school, device, publicKey)
    .run();
  const issued = Math.floor(Date.now() / 1000);
  const nonce = randomBytes(32).toString("base64url");
  const data = new TextEncoder().encode(
    ["SCOLIA-SESSION-V1", school, device, nonce, issued].join("\n"),
  );
  const signature = Buffer.from(
    await crypto.subtle.sign(
      { name: "ECDSA", hash: "SHA-256" },
      pair.privateKey,
      data,
    ),
  ).toString("base64url");
  const result = await call("identity/session", {
    authenticate: false,
    body: {
      school_id: school,
      device_id: device,
      nonce,
      issued_at: issued,
      signature,
    },
  });
  assert.equal(result.status, 200);
  tokens.set(school + device, (await result.json()).access_token);
}

function get(path, school = "a", device = "d1") {
  return call("catalog/" + path, { school, device });
}

function confirm(body = {}, device = "d1") {
  return call("identity/confirm", {
    device,
    body: { user_id: "u", role: "secretariat", password, ...body },
  });
}

try {
  await db.batch(
    [
      "INSERT INTO cloud_schools(id,display_name) VALUES ('a','A'),('b','B')",
      `WITH RECURSIVE nums(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM nums WHERE n<51)
  INSERT INTO cloud_academic_years SELECT 'a',printf('10000000-0000-4000-8000-%012d',n),printf('%d-%d',2000+n,2001+n),'2026-01-01','2026-12-31','Open',0 FROM nums`,
      `WITH RECURSIVE nums(n) AS (VALUES(1) UNION ALL SELECT n+1 FROM nums WHERE n<101)
  INSERT INTO cloud_promotions(school_id,id,year_id,code,name,level,is_active)
  SELECT 'a',printf('20000000-0000-4000-8000-%012d',n),'10000000-0000-4000-8000-000000000001',printf('P%03d',n),'Test',1,1 FROM nums`,
    ].map((q) => db.prepare(q)),
  );
  await db
    .prepare(
      "INSERT INTO cloud_users(school_id,id,login_normalized,role,password_hash,must_change_password) " +
        "SELECT id,'u','U','Secretariat',?,0 FROM cloud_schools",
    )
    .bind(hash)
    .run();
  await registerDevice("a", "d1");
  await registerDevice("a", "d2");
  await registerDevice("b", "d1");
  assert.equal((await confirm({ user_id: "different" })).status, 403);
  assert.equal((await confirm({ role: "direction" })).status, 403);
  assert.equal((await confirm({ password: "incorrect" })).status, 401);
  assert.deepEqual(await (await confirm()).json(), {
    confirmed: true,
    school_id: "a",
    user_id: "u",
    role: "secretariat",
  });
  assert.equal((await confirm({}, "d2")).status, 200);
  assert.equal((await confirm({ password: "x".repeat(5_000) })).status, 413);
  for (let attempt = 0; attempt < 5; attempt++) {
    assert.equal(
      (await confirm({ password: "incorrect" }, attempt % 2 ? "d2" : "d1"))
        .status,
      401,
    );
  }
  assert.equal((await confirm()).status, 429);
  assert.equal((await confirm({}, "d2")).status, 429);
  await db
    .prepare(
      "UPDATE cloud_auth_attempts SET lockout_until=unixepoch()-1 WHERE school_id='a' AND user_id='u'",
    )
    .run();
  assert.equal((await confirm()).status, 200);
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
  const operation = {
    operation_id: "40000000-0000-4000-8000-000000000001",
    section_id: "30000000-0000-4000-8000-000000000001",
    code: "INF",
    name: "Informatique",
    is_active: true,
    expected_revision: 0,
  };
  // Ignorer le premier accusé de réception et rejouer l’opération d’origine.
  assert.equal(
    (await call("catalog/sections", { body: operation })).status,
    201,
  );
  const replay = await call("catalog/sections", { body: operation });
  assert.equal(replay.status, 200);
  assert.equal((await replay.json()).replayed, true);
  const conflict = await call("catalog/sections", {
    device: "d2",
    body: {
      ...operation,
      operation_id: "40000000-0000-4000-8000-000000000002",
      name: "Autre nom",
    },
  });
  assert.equal(conflict.status, 409);
  const received = await (await get("sections?after=0", "a", "d2")).json();
  assert.equal(received.events.length, 1);
  assert.equal(received.events[0].name, "Informatique");
  assert.equal(
    (await (await get("sections?after=0", "b")).json()).events.length,
    0,
  );
  await db
    .prepare(
      "UPDATE cloud_devices SET revoked_by='u',revoked_at=unixepoch() WHERE id='d2'",
    )
    .run();
  assert.equal((await get(path, "a", "d2")).status, 401);
  assert.equal((await confirm({}, "d2")).status, 401);
  assert.equal((await get(path, "a", "d1")).status, 200);
  console.log("D1 local OK");
} finally {
  await proxy.dispose();
}
