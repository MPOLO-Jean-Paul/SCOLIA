import { test } from "node:test";
import assert from "node:assert/strict";
import { webcrypto } from "node:crypto";
import { handleRequest, verifyToken } from "../src/index.mjs";

if (!globalThis.crypto) globalThis.crypto = webcrypto;
const secret = Buffer.alloc(32, 0x64).toString("base64url");
const now = Math.floor(Date.now() / 1000);
const standard = {
  aud: "scolia-api", iss: "scolia-central",
  school_id: "school-a", sub: "secretary", device_id: "pc-1",
  permission_revision: 4, iat: now - 5, exp: now + 200,
};

async function token(claims = standard, signingKey = secret) {
  const header = Buffer.from(JSON.stringify({ alg: "HS256", typ: "JWT" })).toString("base64url");
  const payload = Buffer.from(JSON.stringify(claims)).toString("base64url");
  const unsigned = header + "." + payload;
  const key = await crypto.subtle.importKey("raw", Buffer.from(signingKey, "base64url"),
    { name: "HMAC", hash: "SHA-256" }, false, ["sign"]);
  const signature = await crypto.subtle.sign("HMAC", key, new TextEncoder().encode(unsigned));
  return unsigned + "." + Buffer.from(signature).toString("base64url");
}

function fakeEnvironment(options = {}) {
  const calls = [], cursorWrites = [], revokedWrites = [], invitationWrites = [];
  const env = {
    SCOLIA_AUTH_HMAC_KEY: secret,
    DB: {
      async batch(queries) {
        return Promise.all(queries.map(query => query.all()));
      },
      prepare(sql) {
        return {
          bind(...params) {
            calls.push({ sql, params });
            return {
              async first() {
                if (sql.includes("SELECT id FROM cloud_users"))
                  return options.targetEnabled ? { id: options.targetId ?? "teacher" } : null;
                if (sql.includes("FROM cloud_users")) {
                  if (options.revoked || options.disabled || options.permissionRevisionChanged)
                    return null;
                  return { role: options.role ?? "Secretariat" };
                }
                if (sql.includes("MAX(revision)")) return { latest: options.latest ?? 20 };
                if (sql.includes("FROM cloud_operations")) return options.operation ?? null;
                if (sql.includes("FROM cloud_devices"))
                  return options.alreadyRevoked ? { revoked_at: now - 60 } : null;
                throw Error("unexpected first");
              },
              async all() {
                if (sql.includes("SELECT u.role AS role"))
                  return { results: [{ role: options.role ?? "Secretariat" }] };
                if (sql.includes("FROM cloud_catalog_revisions")) {
                  assert.deepEqual(params, ["school-a"]);
                  return { results: [{ revision: 42 }] };
                }
                if (sql.includes("FROM cloud_promotions")) return { results: options.promotions ?? [] };
                if (sql.includes("FROM cloud_academic_years")) return { results: options.years ?? [] };
                if (sql.includes("FROM cloud_devices")) return { results: options.devices ?? [] };
                if (!sql.includes("FROM cloud_change_log")) throw Error("unexpected all");
                return { results: options.events ?? [
                  { revision: 11, entity_kind: "test", entity_id: "object-1",
                    change_kind: "upsert", payload_sha256: "a".repeat(64), created_at: now },
                ] };
              },
              async run() {
                if (sql.includes("UPDATE cloud_devices")) {
                  revokedWrites.push(params);
                  return { success: true, meta: { changes: options.changeCount ?? 1 } };
                }
                if (sql.includes("INSERT INTO cloud_device_invitations")) {
                  invitationWrites.push(params);
                  return { success: true, meta: { changes: options.invitationChangeCount ?? 1 } };
                }
                if (!sql.includes("INSERT INTO cloud_sync_cursors")) throw Error("unexpected run");
                cursorWrites.push(params);
                return { success: true };
              },
            };
          },
        };
      },
    },
  };
  return { env, calls, cursorWrites, revokedWrites, invitationWrites };
}

async function call(path, { method = "GET", body, claims, env = fakeEnvironment().env, authorization } = {}) {
  const auth = authorization ?? "Bearer " + await token(claims);
  const headers = new Headers({ Authorization: auth });
  if (body !== undefined) headers.set("Content-Type", "application/json");
  return handleRequest(new Request("https://preview.example" + path,
    { method, headers, body: body === undefined ? undefined : JSON.stringify(body) }), env);
}

test("JWT exige signature HMAC, courte durée, audience et révision valides", async () => {
  assert.deepEqual((await verifyToken("Bearer " + await token(), secret))?.school_id, "school-a");
  assert.equal(await verifyToken("Bearer " + await token(), Buffer.alloc(32, 8).toString("base64url")), null);
  assert.equal(await verifyToken("Bearer " + await token({ ...standard, exp: now - 1 }), secret), null);
  assert.equal(await verifyToken("Bearer " + await token({ ...standard, aud: "other-api" }), secret), null);
  assert.equal(await verifyToken("Bearer " + await token({ ...standard, permission_revision: 0 }), secret), null);
  assert.equal(await verifyToken("Bearer " + await token({ ...standard, exp: now + 3000 }), secret), null);
  assert.equal(await verifyToken("Bearer garbage", secret), null);
});

test("aucune route sensible accessible sans compte et appareil autorisés", async () => {
  assert.equal((await call("/v1/sync/events", { authorization: "Bearer broken" })).status, 401);
  assert.equal((await call("/v1/sync/events", { env: fakeEnvironment({ revoked: true }).env })).status, 401);
  assert.equal((await call("/v1/sync/events", { env: fakeEnvironment({ disabled: true }).env })).status, 401);
  assert.equal((await call("/v1/sync/events", { env: fakeEnvironment({ permissionRevisionChanged: true }).env })).status, 401);
  assert.equal((await call("/v1/sync/events", { env: fakeEnvironment({ role: "Enseignant" }).env })).status, 403);
  assert.equal((await call("/v1/sync/events", { env: fakeEnvironment({ role: "Promoteur" }).env })).status, 403);
  assert.equal((await call("/v1/sync/secret")).status, 404);
});

test("la lecture du journal utilise toujours le school_id du jeton vérifié", async () => {
  const { env, calls } = fakeEnvironment();
  const reply = await call("/v1/sync/events?after=10&limit=5&school_id=school-b", { env });
  assert.equal(reply.status, 200);
  const data = await reply.json();
  assert.equal(data.events.length, 1);
  assert.equal(data.next, 11);
  assert.equal(data.includes_payload, false);
  assert.equal(reply.headers.get("Cache-Control"), "no-store");
  assert.deepEqual(calls[0].params, ["school-a", "secretary", "pc-1", 4]);
  assert.deepEqual(calls[1].params, ["school-a", 10, 5]);
  assert.match(calls[1].sql, /WHERE school_id = \?/);
});

test("un curseur invalide ou trop grand est rejeté", async () => {
  for (const path of [
    "/v1/sync/events?after=-1",
    "/v1/sync/events?after=1.5",
    "/v1/sync/events?after=9007199254740999",
    "/v1/sync/events?limit=101",
    "/v1/sync/events?limit=0",
    "/v1/sync/events?limit=NaN",
  ]) assert.equal((await call(path)).status, 400, path);
});

test("ACK authentifié, borné par révision serveur et rattaché au seul appareil", async () => {
  const { env, calls, cursorWrites } = fakeEnvironment({ latest: 12 });
  const ok = await call("/v1/sync/ack", { method: "POST", body: { revision: 8 }, env });
  assert.equal(ok.status, 200);
  assert.deepEqual(cursorWrites[0], ["school-a", "pc-1", 8]);
  assert.match(calls[2].sql, /MAX\(cloud_sync_cursors.last_applied_revision, excluded.last_applied_revision\)/);
  assert.equal((await call("/v1/sync/ack",
    { method: "POST", body: { revision: 13 }, env })).status, 400);
  assert.equal((await call("/v1/sync/ack",
    { method: "POST", body: { revision: -1 }, env })).status, 400);
  assert.equal((await call("/v1/sync/ack",
    { method: "POST", body: { revision: "8" }, env })).status, 400);
  assert.equal(cursorWrites.length, 1);
});

test("la lecture échoue sans base ni clé et ne divulgue pas les données", async () => {
  const reply = await call("/v1/sync/events", { env: { DB: null } });
  assert.equal(reply.status, 503);
  const info = await reply.json();
  assert.deepEqual(info, { error: "not_configured" });
});

test("le compte non privilégié ne peut pas confirmer un curseur", async () => {
  const { env, cursorWrites } = fakeEnvironment({ role: "Enseignant" });
  const reply = await call("/v1/sync/ack", { method: "POST", body: { revision: 1 }, env });
  assert.equal(reply.status, 403);
  assert.equal(cursorWrites.length, 0);
});

test("le secrétariat liste uniquement les appareils de son établissement sans secrets", async () => {
  const { env, calls } = fakeEnvironment({ devices: [
    { device_id: "pc-1", user_id: "secretary", approved_by: "admin",
      approved_at: 100, revoked_at: null, revoked_by: null },
  ] });
  const response = await call("/v1/admin/devices?school_id=another-school", { env });
  assert.equal(response.status, 200);
  const data = await response.json();
  assert.equal(data.devices[0].device_id, "pc-1");
  assert.equal(JSON.stringify(data).includes("secret_key"), false);
  assert.deepEqual(calls[1].params, ["school-a", "", 50]);
  assert.match(calls[1].sql, /WHERE school_id = \?/);
});

test("la pagination des appareils ignore toute autre école et rejette un curseur invalide", async () => {
  const { env, calls } = fakeEnvironment({ devices: [
    { device_id: "phone-08", user_id: "teacher", approved_by: "secretary",
      approved_at: 100, revoked_at: null, revoked_by: null },
  ] });
  const ok = await call("/v1/admin/devices?school_id=school-b&after=phone-07&limit=1", { env });
  assert.equal(ok.status, 200);
  assert.deepEqual(calls[1].params, ["school-a", "phone-07", 1]);
  const page = await ok.json();
  assert.equal(page.next, "phone-08");
  assert.equal(page.has_more, true);
  assert.equal((await call("/v1/admin/devices?after=../../other", { env })).status, 400);
  assert.equal((await call("/v1/admin/devices?limit=101", { env })).status, 400);
  assert.equal((await call("/v1/admin/devices?limit=abc", { env })).status, 400);
});

test("le secrétariat révoque un autre appareil et conserve son identité dans D1", async () => {
  const { env, calls, revokedWrites } = fakeEnvironment();
  const response = await call("/v1/admin/devices/revoke", {
    method: "POST", body: { device_id: "phone-7" }, env,
  });
  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(),
    { device_id: "phone-7", revoked: true, already_revoked: false });
  assert.deepEqual(revokedWrites, [["secretary", "school-a", "phone-7"]]);
  assert.match(calls[1].sql, /revoked_by = \?/);
  assert.match(calls[1].sql, /WHERE school_id = \?/);
});

test("une révocation répétée reste idempotente et un appareil d'une autre école est invisible", async () => {
  const existing = fakeEnvironment({ changeCount: 0, alreadyRevoked: true });
  const again = await call("/v1/admin/devices/revoke", {
    method: "POST", body: { device_id: "phone-old" }, env: existing.env,
  });
  assert.equal(again.status, 200);
  assert.equal((await again.json()).already_revoked, true);
  assert.deepEqual(existing.calls[2].params, ["school-a", "phone-old"]);

  const foreign = fakeEnvironment({ changeCount: 0 });
  const missing = await call("/v1/admin/devices/revoke", {
    method: "POST", body: { device_id: "school-b-phone" }, env: foreign.env,
  });
  assert.equal(missing.status, 404);
  assert.deepEqual(foreign.calls[2].params, ["school-a", "school-b-phone"]);
});

test("le secrétariat ne peut révoquer sa propre connexion active ni injecter une école", async () => {
  const { env, revokedWrites } = fakeEnvironment();
  for (const body of [
    { device_id: "pc-1" },
    { device_id: "phone-7", school_id: "school-b" },
    { device_id: "" }, { device_id: "x".repeat(129) },
    { device_id: "../secret" }, { device_id: 123 },
  ]) {
    const response = await call("/v1/admin/devices/revoke", { method: "POST", body, env });
    assert.equal(response.status, body.device_id === "pc-1" ? 409 : 400);
  }
  assert.deepEqual(revokedWrites, []);
});

test("enseignant et promoteur ne voient ni ne révoquent les appareils", async () => {
  for (const role of ["Enseignant", "Promoteur", "Comptabilite"]) {
    const { env, revokedWrites } = fakeEnvironment({ role });
    assert.equal((await call("/v1/admin/devices", { env })).status, 403);
    assert.equal((await call("/v1/admin/devices/revoke",
      { method: "POST", body: { device_id: "phone-7" }, env })).status, 403);
    assert.deepEqual(revokedWrites, []);
  }
});

test("suivi de l'opération 202 : pending reste provisoire et applied est définitif", async () => {
  const op = "operation_202_test";
  const { env, calls } = fakeEnvironment({ role: "Enseignant", operation: {
    outcome: "pending", received_at: 123, settled_at: null,
  } });
  const response = await call("/v1/sync/operations/" + op, { env });
  assert.equal(response.status, 200);
  assert.deepEqual(await response.json(), {
    operation_id: op, status: "pending", finalized: false,
    received_at: 123, settled_at: null,
  });
  assert.deepEqual(calls[1].params, ["school-a", op, "secretary", "pc-1"]);
  assert.match(calls[1].sql, /actor_user_id = \?/);
  assert.match(calls[1].sql, /device_id = \?/);
  assert.doesNotMatch(calls[1].sql, /result_json/);
});

test("une écriture appliquée ou rejetée est signalée sans divulguer le contenu", async () => {
  for (const outcome of ["applied", "rejected"]) {
    const { env } = fakeEnvironment({ operation: {
      outcome, received_at: 1, settled_at: 22, result_json: "{\"secret\":true}",
    } });
    const response = await call("/v1/sync/operations/id-01", { env });
    assert.equal(response.status, 200);
    const data = await response.json();
    assert.equal(data.finalized, true);
    assert.equal(data.status, outcome);
    assert.equal(JSON.stringify(data).includes("secret"), false);
    assert.equal(JSON.stringify(data).includes("result_json"), false);
  }
});

test("l'accusé d'une autre session est invisible et les identifiants malformés sont rejetés", async () => {
  const { env, calls } = fakeEnvironment();
  const response = await call("/v1/sync/operations/other-user-op", { env });
  assert.equal(response.status, 404);
  assert.deepEqual(calls[1].params, ["school-a", "other-user-op", "secretary", "pc-1"]);
  for (const path of [
    "/v1/sync/operations/..%2Fother", "/v1/sync/operations/x%20y",
    "/v1/sync/operations/" + "x".repeat(129),
  ]) {
    assert.equal((await call(path, { env })).status, 400, path);
  }
  assert.equal((await call("/v1/sync/operations/my-op",
    { env: fakeEnvironment({ revoked: true, operation: { outcome: "applied" } }).env })).status, 401);
});

test("invitation secrétariat : code non stocké et expiration courte", async () => {
  const { env, calls, invitationWrites } = fakeEnvironment({ targetEnabled: true });
  const before = Math.floor(Date.now() / 1000);
  const response = await call("/v1/admin/devices/invite", {
    method: "POST", body: { target_user_id: "teacher" }, env,
  });
  assert.equal(response.status, 201);
  const data = await response.json();
  assert.equal(data.activation, "requires_authenticated_claim");
  assert.equal(data.target_user_id, "teacher");
  assert.match(data.token, /^[A-Za-z0-9_-]{43}$/);
  assert.match(data.invitation_id, /^[0-9a-f-]{36}$/);
  assert.ok(data.expires_at >= before + 599 && data.expires_at <= before + 602);
  assert.deepEqual(calls[1].params, ["school-a", "teacher"]);
  const record = invitationWrites[0];
  assert.equal(record[1], "school-a");
  assert.equal(record[2], "teacher");
  assert.equal(record[3], "secretary");
  assert.equal(record[5], data.expires_at);
  assert.equal(record[6], "school-a");
  assert.equal(record[7], "teacher");
  assert.equal(record[4].length, 64);
  const digest = await crypto.subtle.digest("SHA-256", Buffer.from(data.token, "base64url"));
  assert.equal(record[4], Buffer.from(digest).toString("hex"));
  assert.ok(!JSON.stringify(record).includes(data.token));
  assert.equal(response.headers.get("Cache-Control"), "no-store");
});

test("une invitation ne cible pas un compte extérieur ou désactivé", async () => {
  const { env, invitationWrites, calls } = fakeEnvironment({ targetEnabled: false });
  const malformed = await call("/v1/admin/devices/invite", {
    method: "POST", body: { target_user_id: "foreign-user", school_id: "school-b" }, env,
  });
  assert.equal(malformed.status, 400);
  const unknown = await call("/v1/admin/devices/invite", {
    method: "POST", body: { target_user_id: "foreign-user" }, env,
  });
  assert.equal(unknown.status, 404);
  assert.deepEqual(calls[2].params, ["school-a", "foreign-user"]);
  assert.deepEqual(invitationWrites, []);
});

test("enseignant et comptabilité ne peuvent inviter, le QR seul n'ouvre aucun compte", async () => {
  for (const role of ["Enseignant", "Promoteur", "Comptabilite"]) {
    const { env, invitationWrites } = fakeEnvironment({ role, targetEnabled: true });
    assert.equal((await call("/v1/admin/devices/invite", {
      method: "POST", body: { target_user_id: "teacher" }, env,
    })).status, 403);
    assert.deepEqual(invitationWrites, []);
  }
  assert.equal((await call("/v1/admin/devices/accept", {
    method: "POST", body: { token: "fake-token" },
  })).status, 404);
  assert.equal((await call("/v1/admin/devices/invite", {
    method: "POST", body: { target_user_id: "../bad" },
    env: fakeEnvironment({ targetEnabled: true }).env,
  })).status, 400);
});

test("au-delà de trois QR actifs pour un compte, l'invitation est refusée", async () => {
  const { env, invitationWrites } = fakeEnvironment({
    targetEnabled: true, invitationChangeCount: 0,
  });
  const response = await call("/v1/admin/devices/invite", {
    method: "POST", body: { target_user_id: "teacher" }, env,
  });
  assert.equal(response.status, 429);
  assert.deepEqual(await response.json(), { error: "too_many_active_invitations" });
  assert.equal(invitationWrites.length, 1);
  assert.equal(invitationWrites[0][6], "school-a");
  assert.equal(invitationWrites[0][7], "teacher");
});

test("calendrier central : lecture paginée des années et de toutes leurs périodes", async () => {
  const year = "10000000-0000-4000-8000-000000000001";
  const second = "10000000-0000-4000-8000-000000000002";
  const row = { id: year, label: "2026-2027", start_date: "2026-09-01",
    end_date: "2027-06-30", status: "Open", is_current: 1 };
  const { env, calls } = fakeEnvironment({ years: [
    { ...row, period_id: "p1", period_order: 1, period_name: "Septembre", month: 9,
      calendar_year: 2026, due_date: "2026-10-06" },
    { ...row, period_id: "p2", period_order: 2, period_name: "Octobre", month: 10,
      calendar_year: 2026, due_date: "2026-11-06" },
    { ...row, id: second, label: "2027-2028", period_id: null },
  ] });
  const reply = await call("/v1/catalog/academic-years?limit=1&school_id=school-b", { env });
  assert.equal(reply.status, 200);
  assert.equal(reply.headers.get("Cache-Control"), "no-store");
  const data = await reply.json();
  assert.equal(data.school_id, "school-a");
  assert.equal(data.revision, 42);
  assert.equal(data.years.length, 1);
  assert.equal(data.years[0].is_current, true);
  assert.deepEqual(data.years[0].periods.map(p => p.order), [1, 2]);
  assert.equal(data.next, year);
  assert.equal(data.has_more, true);
  assert.deepEqual(calls[1].params, ["school-a", "", 2, "school-a"]);
  assert.match(calls[1].sql, /p.school_id=\? AND p.year_id=y.id/);
});

test("calendrier central : accès révoqué, rôle non autorisé et création invalide", async () => {
  const path = "/v1/catalog/academic-years";
  for (const options of [{ revoked: true }, { disabled: true }, { permissionRevisionChanged: true }]) {
    const { env, calls } = fakeEnvironment(options);
    assert.equal((await call(path, { env })).status, 401);
    assert.equal(calls.length, 1);
  }
  const denied = fakeEnvironment({ role: "Enseignant" });
  assert.equal((await call(path, { env: denied.env })).status, 403);
  assert.equal(denied.calls.length, 1);
  assert.equal((await call(path, { env: denied.env, method: "POST", body: {} })).status, 403);
  assert.equal((await call(path, { method: "POST", body: {} })).status, 400);
  for (const query of ["?limit=51", "?limit=0", "?after=invalid", "?limit=1.2"])
    assert.equal((await call(path + query)).status, 400);
  const empty = await call(path);
  assert.deepEqual(await empty.json(), { revision: 42, school_id: "school-a", years: [], next: "", has_more: false });
});

test("promotions : lecture bornée par école et année, sans frais", async () => {
  const year = "10000000-0000-4000-8000-000000000001";
  const id = "20000000-0000-4000-8000-000000000001";
  const row = { id, code: "INF1", name: "Première infirmière", section_id: null,
    section_name: null, level: 1, capacity: 30, is_active: 1,
    school_cycle_id: null, academic_unit_id: null, next_promotion_code: "INF2",
    monthly_fee: 55000 };
  const { env, calls } = fakeEnvironment({ promotions: [row,
    { ...row, id: "20000000-0000-4000-8000-000000000002", code: "INF2" }] });
  const result = await call("/v1/catalog/promotions?year_id=" + year + "&limit=1&school_id=school-b", { env });
  assert.equal(result.status, 200);
  const data = await result.json();
  assert.equal(data.school_id, "school-a");
  assert.equal(data.year_id, year);
  assert.equal(data.revision, 42);
  assert.equal(data.promotions.length, 1);
  assert.equal(data.promotions[0].is_active, true);
  assert.equal("monthly_fee" in data.promotions[0], false);
  assert.equal(data.next, id);
  assert.equal(data.has_more, true);
  assert.deepEqual(calls[1].params, ["school-a", year, "", 2]);
  assert.match(calls[1].sql, /s.school_id=p.school_id/);
});

test("promotions : accès non autorisé et mutation refusés", async () => {
  const year = "10000000-0000-4000-8000-000000000001";
  const path = "/v1/catalog/promotions?year_id=" + year;
  for (const [options,status] of [[{ revoked: true },401], [{role:"Enseignant"},403]]) {
    const { env, calls } = fakeEnvironment(options);
    assert.equal((await call(path, { env })).status, status);
    assert.equal(calls.length, 1);
  }
  assert.equal((await call(path, { method: "POST", body: {} })).status, 404);
  assert.equal((await call("/v1/catalog/promotions")).status, 400);
  assert.equal((await call(path + "&limit=101")).status, 400);
  assert.equal((await call(path + "&after=bad")).status, 400);
});
