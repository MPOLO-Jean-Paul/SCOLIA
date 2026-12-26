import test from "node:test";
import assert from "node:assert/strict";
import worker from "../src/index.mjs";
import { parseAutomaticRegistration, AUTOMATIC_NOTICE_VERSION } from "../src/automatic-registration.mjs";
import { testDatabase } from "./fixtures/test-database.mjs";

function configured(t) {
  const { sqlite, db } = testDatabase();
  t.after(() => sqlite.close());
  const env = { OWNER_DB: db, OWNER_ADMIN_TOKEN: "owner-fictif-tests-inscription-2026",
    OWNER_ACCESS_AUD: "audience-access-fictive-inscription-2026" };
  const body = () => ({ mode: "automatic", notice_version: AUTOMATIC_NOTICE_VERSION,
    school_id: crypto.randomUUID(), school_name: "École fictive Les Étoiles", official_code: "TEST-243",
    city: "Ville fictive", contact_email: "ecole@example.org", installation_id: crypto.randomUUID().replaceAll("-", ""),
    server_device_name: "Serveur de test", registration_key: Buffer.from(crypto.getRandomValues(new Uint8Array(32))).toString("base64url"),
    app_version: "1.3.21", platform: "Android" });
  const register = value => worker.fetch(new Request("https://console.example.org/api/v1/register", {
    method: "POST", headers: { "Content-Type": "application/json", "CF-Connecting-IP": "192.0.2.12" },
    body: JSON.stringify(value)
  }), env);
  async function request(path, method, value, token) {
    return worker.fetch(new Request("https://console.example.org" + path, {
      method, headers: { "Content-Type": "application/json", ...(token ? { Authorization: "Bearer " + token } : {}) },
      body: value ? JSON.stringify(value) : undefined
    }), env, token === env.OWNER_ADMIN_TOKEN ? { access: { aud: env.OWNER_ACCESS_AUD } } : undefined);
  }
  return { sqlite, db, env, body, register, request };
}

test("Une configuration inscrit l'école, le serveur et sa notification dans la même transaction", async t => {
  const app = configured(t), body = app.body();
  const response = await app.register(body);
  assert.equal(response.status, 201);
  const result = await response.json();
  assert.equal(result.school_token, body.registration_key);
  const school = app.sqlite.prepare("SELECT * FROM schools").get();
  assert.equal(school.id, result.school_id);
  assert.equal(school.local_school_id, body.school_id);
  assert.equal(school.official_code, "TEST-243");
  assert.equal(school.registration_mode, "automatic");
  assert.equal(school.billing_enabled, 0);
  const device = app.sqlite.prepare("SELECT * FROM server_devices").get();
  assert.equal(device.app_version, "1.3.21");
  assert.equal(device.platform, "Android");
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM owner_notifications").get().n, 1);
  const token = app.sqlite.prepare("SELECT token_hash FROM school_tokens").get().token_hash;
  assert.notEqual(token, body.registration_key);
});

test("Reprise réseau et requêtes simultanées gardent une seule école et une seule notification", async t => {
  const app = configured(t), body = app.body();
  const responses = await Promise.all(Array.from({ length: 8 }, () => app.register(body)));
  const records = await Promise.all(responses.map(async response => {
    assert.ok([200, 201].includes(response.status));
    return response.json();
  }));
  assert.equal(new Set(records.map(record => record.school_id)).size, 1);
  for (const table of ["schools", "server_devices", "school_tokens", "automatic_registrations", "owner_notifications"])
    assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM " + table).get().n, 1, table);
});

test("Une autre clé ne peut reprendre l'identité d'une installation existante", async t => {
  const app = configured(t), body = app.body();
  assert.equal((await app.register(body)).status, 201);
  assert.equal((await app.register({ ...body, registration_key: app.body().registration_key })).status, 409);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM schools").get().n, 1);
});

test("Une transaction interrompue ne laisse ni école partielle ni notification fantôme", async t => {
  const app = configured(t), body = app.body();
  app.sqlite.exec("CREATE TRIGGER fail_registration BEFORE INSERT ON owner_notifications BEGIN SELECT RAISE(ABORT,'interruption fictive'); END;");
  assert.equal((await app.register(body)).status, 503);
  for (const table of ["schools", "school_tokens", "server_devices", "automatic_registrations", "owner_notifications"])
    assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM " + table).get().n, 0, table);
  app.sqlite.exec("DROP TRIGGER fail_registration");
  assert.equal((await app.register(body)).status, 201);
});

test("Le protocole conserve seulement les métadonnées d'établissement autorisées", t => {
  const app = configured(t), body = app.body();
  const projected = parseAutomaticRegistration({ ...body, password: "fictif", users: ["compte fictif"], students: ["fictif"] });
  assert.ok(projected);
  for (const key of ["password", "users", "students"]) assert.equal(key in projected, false);
  for (const change of [{ school_id: "invalide" }, { registration_key: "court" }, { app_version: "script()" },
    { platform: "javascript:" }, { notice_version: "ancienne" }])
    assert.equal(parseAutomaticRegistration({ ...body, ...change }), null);
});

test("Le quota des nouvelles inscriptions n'empêche jamais la reprise d'une inscription connue", async t => {
  const app = configured(t), known = app.body();
  assert.equal((await app.register(known)).status, 201);
  const bucket = app.sqlite.prepare("SELECT bucket FROM registration_limits WHERE bucket LIKE 'ip-hour:%'").get().bucket;
  app.sqlite.prepare("UPDATE registration_limits SET request_count=60 WHERE bucket=?").run(bucket);
  assert.equal((await app.register(app.body())).status, 429);
  assert.equal((await app.register(known)).status, 200);
});

test("Les versions des clients restent rattachées à leur école sans devenir des serveurs", async t => {
  const app = configured(t), body = app.body();
  const registered = await (await app.register(body)).json();
  const event = { event_id: crypto.randomUUID(), event: "online", installation_id: crypto.randomUUID().replaceAll("-", ""),
    server_device_name: "Téléphone de test lié", occurred_at: new Date().toISOString(),
    app_version: "1.3.20", platform: "Android", device_role: "client" };
  assert.equal((await app.request("/api/v1/heartbeat", "POST", event, registered.school_token)).status, 200);
  assert.equal((await app.request("/api/v1/heartbeat", "POST", event, registered.school_token)).status, 200);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM server_devices").get().n, 1);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM client_installations").get().n, 1);
  const listing = await (await app.request("/api/v1/owner/schools", "GET", null, app.env.OWNER_ADMIN_TOKEN)).json();
  assert.equal(listing.schools[0].device_count, 2);
  assert.deepEqual(listing.schools[0].app_versions, ["1.3.21", "1.3.20"]);
  assert.equal(listing.schools[0].official_code, "TEST-243");
  const devices = await (await app.request("/api/v1/owner/installations", "GET", null, app.env.OWNER_ADMIN_TOKEN)).json();
  assert.equal(devices.installations.length, 2);
  assert.equal(devices.installations.find(device => device.device_role === "client").public_ip, null);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM owner_notifications").get().n, 1);
});

test("Une ancienne observation ne remplace pas la dernière version déclarée du téléphone", async t => {
  const app = configured(t), body = app.body();
  const registered = await (await app.register(body)).json();
  const event = { event_id: crypto.randomUUID(), event: "online", installation_id: crypto.randomUUID().replaceAll("-", ""),
    server_device_name: "Client fictif", occurred_at: new Date().toISOString(),
    app_version: "1.3.21", platform: "Android", device_role: "client" };
  await app.request("/api/v1/heartbeat", "POST", event, registered.school_token);
  await app.request("/api/v1/heartbeat", "POST", { ...event, event_id: crypto.randomUUID(),
    occurred_at: new Date(Date.now() - 3600_000).toISOString(), app_version: "1.3.19" }, registered.school_token);
  assert.equal(app.sqlite.prepare("SELECT app_version FROM client_installations").get().app_version, "1.3.21");
});

test("Seul le serveur authentifié actualise l'identité de son établissement", async t => {
  const app = configured(t), body = app.body();
  const registered = await (await app.register(body)).json();
  const event = { event_id: crypto.randomUUID(), event: "online", installation_id: body.installation_id,
    server_device_name: body.server_device_name, occurred_at: new Date().toISOString(), device_role: "server",
    school_identity: { school_id: body.school_id, school_name: "École fictive renommée", official_code: "TEST-NOUVEAU" } };
  await app.request("/api/v1/heartbeat", "POST", event, registered.school_token);
  assert.equal(app.sqlite.prepare("SELECT official_code FROM schools").get().official_code, "TEST-NOUVEAU");
  await app.request("/api/v1/heartbeat", "POST", { ...event, event_id: crypto.randomUUID(), device_role: "client",
    school_identity: { ...event.school_identity, official_code: "NON-AUTORISE" } }, registered.school_token);
  assert.equal(app.sqlite.prepare("SELECT official_code FROM schools").get().official_code, "TEST-NOUVEAU");
  const response = await app.request("/api/v1/owner/installations", "GET", null, registered.school_token);
  assert.equal(response.status, 403);
});

test("Un nom court accepté par la configuration scolaire peut aussi être enregistré", async t => {
  const app = configured(t);
  assert.equal((await app.register({ ...app.body(), school_name: "X" })).status, 201);
});
