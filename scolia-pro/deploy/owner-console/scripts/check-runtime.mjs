// Vrai workerd, D1 et objet durable locaux ; tous les appels sortants sont interceptés.
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import { Miniflare, convertV4MiniflareOptions } from "miniflare";
import { ownerPushRequest } from "../src/owner-push.mjs";
import { OWNER_SERVICE_VERSION } from "../src/version.mjs";
const root = new URL("../", import.meta.url).pathname;
const bundle = root + ".runtime-smoke";
const sent = [];
const token = "owner-fictif-workerd-notifications-2026";
const runtime = new Miniflare(convertV4MiniflareOptions({ modules: true, scriptPath: bundle + "/index.js",
  modulesRoot: bundle, rootPath: bundle, compatibilityDate: "2026-11-08", d1Databases: { OWNER_DB: "owner-test-runtime" },
  durableObjects: { OWNER_NOTIFICATIONS: { className: "OwnerNotifications", useSQLite: true } },
  bindings: { OWNER_ADMIN_TOKEN: token, OWNER_ACCESS_AUD: "audience-fictive-runtime-2026" },
  outboundService: async request => {
    assert.equal(new URL(request.url).hostname, "fcm.googleapis.com");
    assert.equal(request.headers.get("content-encoding"), "aes128gcm");
    sent.push({ encoding: request.headers.get("content-encoding"), size: (await request.arrayBuffer()).byteLength });
    return new Response(null, { status: 201 });
  }
}));
try {
  const db = await runtime.getD1Database("OWNER_DB");
  for (const name of readdirSync(root + "migrations").filter(name => name.endsWith(".sql")).sort()) {
    const sql = readFileSync(root + "migrations/" + name, "utf8").replace(/--[^\n]*/g, "");
    for (const command of sql.split(";").map(part => part.trim()).filter(Boolean)) await db.prepare(command).run();
  }
  const helpers = { jsonBody: request => request.json(),
    sha: async value => Buffer.from(await crypto.subtle.digest("SHA-256", new TextEncoder().encode(value))).toString("hex"),
    result: (value, status = 200) => Response.json(value, { status }), fail: (error, status) => Response.json({ error }, { status }) };
  const env = { OWNER_DB: db, OWNER_ADMIN_TOKEN: token };
  const keyUrl = new URL("https://console.example.org/api/v1/owner/notifications/push/key");
  const keys = await (await ownerPushRequest(new Request(keyUrl), env, keyUrl, helpers)).json();
  const pair = await crypto.subtle.generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"]);
  const endpoint = "https://fcm.googleapis.com/fcm/send/runtime-fictif";
  const subscription = { endpoint, keys: {
    p256dh: Buffer.from(await crypto.subtle.exportKey("raw", pair.publicKey)).toString("base64url"),
    auth: Buffer.from(crypto.getRandomValues(new Uint8Array(16))).toString("base64url") } };
  const subscribeUrl = new URL("https://console.example.org/api/v1/owner/notifications/push");
  const saved = await ownerPushRequest(new Request(subscribeUrl, { method: "POST", body: JSON.stringify({ public_key: keys.public_key, subscription }) }), env, subscribeUrl, helpers);
  assert.equal(saved.status, 201);
  const identity = { mode: "automatic", notice_version: "2026-11-29", school_id: crypto.randomUUID(),
    school_name: "École fictive workerd", official_code: "RUNTIME-243", installation_id: crypto.randomUUID().replaceAll("-", ""),
    registration_key: Buffer.from(crypto.getRandomValues(new Uint8Array(32))).toString("base64url"),
    server_device_name: "Téléphone test", app_version: "1.3.21", platform: "Android" };
  const health = await (await runtime.dispatchFetch("https://school.example.org/health")).json();
  assert.equal(health.version, OWNER_SERVICE_VERSION);
  const register = () => runtime.dispatchFetch("https://school.example.org/api/v1/register", { method: "POST",
    headers: { "Content-Type": "application/json" }, body: JSON.stringify(identity) });
  const first=await register(); assert.equal(first.status, 201); await first.text();
  const limit = Date.now() + 15000;
  while (!sent.length && Date.now() < limit) await new Promise(resolve => setTimeout(resolve, 50));
  assert.equal(sent.length, 1);
  assert.equal((await register()).status, 200);
  const events = await db.prepare("SELECT count(*) AS total FROM owner_notifications").first();
  assert.equal(events.total, 1);
  const delivery = await db.prepare("SELECT push_at FROM owner_notifications").first();
  assert.ok(delivery.push_at);
  assert.equal((await runtime.dispatchFetch("https://console.example.org/api/v1/owner/notifications")).status, 403);
  const report = { runtime: "Cloudflare workerd", service: health.version, migrations: 8, registration: 201,
    replay: 200, notifications: events.total, encryptedPush: sent, anonymousOwnerDenied: true };
  console.log(JSON.stringify(report));
} finally { await runtime.dispose(); }
