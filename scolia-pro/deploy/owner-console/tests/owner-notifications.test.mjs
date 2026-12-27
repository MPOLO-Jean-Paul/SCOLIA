import test from "node:test";
import assert from "node:assert/strict";
import { Script } from "node:vm";
import worker from "../src/index.mjs";
import { dispatchNotifications, OwnerNotifications } from "../src/owner-notifications.mjs";
import { vapidKeys } from "../src/owner-push.mjs";
import { testDatabase } from "./fixtures/test-database.mjs";

const host = "https://console.example.org";
function setup(t) {
  const { db, sqlite } = testDatabase();
  t.after(() => sqlite.close());
  const env = { OWNER_DB: db, OWNER_ADMIN_TOKEN: "owner-secret-fictif-notifications-2026",
    OWNER_ACCESS_AUD: "audience-fictive-notifications-2026" };
  async function request(path, method = "GET", body, { access = true, token = true } = {}) {
    return worker.fetch(new Request(host + path, { method,
      headers: { "Content-Type": "application/json", ...(token ? { Authorization: "Bearer " + env.OWNER_ADMIN_TOKEN } : {}) },
      body: body ? JSON.stringify(body) : undefined }), env, access ? { access: { aud: env.OWNER_ACCESS_AUD } } : undefined);
  }
  function seed(created = Date.now()) {
    const school = crypto.randomUUID(), id = crypto.randomUUID();
    sqlite.prepare("INSERT INTO schools(id,name,created_at,last_seen,consent_version,official_code) VALUES(?,?,?,?,?,?)")
      .run(school, "École fictive <script>alert(1)</script>", created, created, "2026-11-29", "T-243");
    sqlite.prepare("INSERT INTO owner_notifications(id,kind,school_id,installation_hash,created_at) VALUES(?,'school_registered',?,'installation-test',?)")
      .run(id, school, created);
    return { id, school, created };
  }
  return { db, sqlite, env, request, seed };
}
async function browserSubscription(suffix = crypto.randomUUID()) {
  const keys = await crypto.subtle.generateKey({ name: "ECDH", namedCurve: "P-256" }, true, ["deriveBits"]);
  const publicKey = new Uint8Array(await crypto.subtle.exportKey("raw", keys.publicKey));
  const auth = crypto.getRandomValues(new Uint8Array(16));
  return { privateKey: keys.privateKey, publicKey, auth, subscription: {
    endpoint: "https://fcm.googleapis.com/fcm/send/fictif-" + suffix,
    keys: { p256dh: Buffer.from(publicKey).toString("base64url"), auth: Buffer.from(auth).toString("base64url") }
  } };
}
async function enable(app, browser) {
  const keys = await (await app.request("/api/v1/owner/notifications/push/key")).json();
  const response = await app.request("/api/v1/owner/notifications/push", "POST", { public_key: keys.public_key, subscription: browser.subscription });
  assert.equal(response.status, 201, await response.clone().text());
  return response.json();
}
// Déchiffrement côté navigateur selon RFC 8291 : le vrai payload n'est pas une simple simulation JSON.
async function decryptPush(buffer, browser) {
  const payload = new Uint8Array(buffer), salt = payload.slice(0, 16), keyLength = payload[20];
  const sender = payload.slice(21, 21 + keyLength);
  const publicKey = await crypto.subtle.importKey("raw", sender, { name: "ECDH", namedCurve: "P-256" }, false, []);
  const secret = await crypto.subtle.deriveBits({ name: "ECDH", public: publicKey }, browser.privateKey, 256);
  async function hkdf(key, salt, info, length) {
    return crypto.subtle.deriveBits({ name: "HKDF", hash: "SHA-256", salt, info },
      await crypto.subtle.importKey("raw", key, "HKDF", false, ["deriveBits"]), length);
  }
  const text = new TextEncoder(), info = Buffer.concat([text.encode("WebPush: info\0"), browser.publicKey, sender]);
  const ikm = await hkdf(secret, browser.auth, info, 256);
  const key = await crypto.subtle.importKey("raw", await hkdf(ikm, salt, text.encode("Content-Encoding: aes128gcm\0"), 128), "AES-GCM", false, ["decrypt"]);
  const iv = await hkdf(ikm, salt, text.encode("Content-Encoding: nonce\0"), 96);
  const content = new Uint8Array(await crypto.subtle.decrypt({ name: "AES-GCM", iv }, key, payload.slice(21 + keyLength)));
  let end = content.length - 1;
  while (content[end] === 0) end--;
  assert.equal(content[end], 2);
  return JSON.parse(new TextDecoder().decode(content.slice(0, end)));
}

test("Notifications et abonnements exigent Access et le jeton, le Service Worker reste protégé", async t => {
  const app = setup(t);
  for (const path of ["/api/v1/owner/notifications", "/api/v1/owner/notifications/push/key"]) {
    assert.equal((await app.request(path, "GET", undefined, { access: false })).status, 403);
    assert.equal((await app.request(path, "GET", undefined, { token: false })).status, 401);
  }
  assert.equal((await app.request("/console/sw.js", "GET", undefined, { access: false })).status, 403);
  const response = await app.request("/console/sw.js");
  assert.equal(response.headers.get("Service-Worker-Allowed"), "/console");
  const script = await response.text();
  assert.doesNotThrow(() => new Script(script));
  assert.ok(!script.includes(app.env.OWNER_ADMIN_TOKEN));
});

test("La liste et la lecture des notifications sont durables et ne livrent aucun secret", async t => {
  const app = setup(t), event = app.seed();
  let feed = await (await app.request("/api/v1/owner/notifications")).json();
  assert.equal(feed.unread, 1); assert.equal(feed.notifications[0].id, event.id);
  assert.ok(!JSON.stringify(feed).includes("installation-test"));
  assert.equal((await app.request("/api/v1/owner/notifications/read", "POST", { ids: [event.id] })).status, 200);
  feed = await (await app.request("/api/v1/owner/notifications")).json();
  assert.equal(feed.unread, 0); assert.ok(feed.notifications[0].read_at);
  assert.equal((await app.request("/api/v1/owner/notifications/read", "POST", { ids: ["x') OR 1=1 --"] })).status, 400);
});

test("Les clés VAPID privées et les abonnements sont chiffrés, les destinations arbitraires refusées", async t => {
  const app = setup(t), browser = await browserSubscription();
  const keys = await vapidKeys(app.env, true), again = await vapidKeys(app.env, true);
  assert.equal(keys.publicKey, again.publicKey);
  const publicResponse = await (await app.request("/api/v1/owner/notifications/push/key")).json();
  assert.deepEqual(Object.keys(publicResponse), ["public_key"]);
  const saved = await enable(app, browser);
  const raw = JSON.stringify(app.sqlite.prepare("SELECT * FROM owner_settings").all()) + JSON.stringify(app.sqlite.prepare("SELECT * FROM owner_push_subscriptions").all());
  for (const secret of [keys.privateKey, browser.subscription.endpoint, browser.subscription.keys.auth]) assert.ok(!raw.includes(secret));
  for (const endpoint of ["http://fcm.googleapis.com/push", "https://127.0.0.1/push", "https://fcm.googleapis.com.evil.example/push", "https://user@fcm.googleapis.com/push"]) {
    const response = await app.request("/api/v1/owner/notifications/push", "POST", { public_key: keys.publicKey, subscription: { ...browser.subscription, endpoint } });
    assert.equal(response.status, 400, endpoint);
  }
  assert.equal((await app.request("/api/v1/owner/notifications/push/" + saved.id, "DELETE")).status, 200);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM owner_push_subscriptions").get().n, 0);
});

test("Le navigateur déchiffre la vraie alerte et les reprises ne renvoient pas une livraison réussie", async t => {
  const app = setup(t), browser = await browserSubscription();
  await enable(app, browser);
  const event = app.seed(Date.now() + 1);
  const sent = [];
  app.env.PUSH_FETCH = async (url, payload) => {
    assert.equal(url, browser.subscription.endpoint);
    assert.equal(payload.headers["content-encoding"], "aes128gcm");
    assert.equal(payload.redirect, "manual");
    assert.ok(!JSON.stringify(payload.headers).includes(app.env.OWNER_ADMIN_TOKEN));
    sent.push(await decryptPush(payload.body, browser));
    return new Response(null, { status: 201 });
  };
  const now = event.created + 1;
  await Promise.all([dispatchNotifications(app.env, now), dispatchNotifications(app.env, now)]);
  await dispatchNotifications(app.env, now + 300000);
  assert.equal(sent.length, 1);
  assert.equal(sent[0].school_id, event.school); assert.equal(sent[0].id, event.id);
  assert.equal(sent[0].title, "SCOLIA · Nouvelle école configurée");
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM owner_notification_receipts").get().n, 1);
});

test("Un fournisseur indisponible est repris sans renvoyer aux appareils déjà servis ; les abonnements expirés sont retirés", async t => {
  const app = setup(t), a = await browserSubscription("a"), b = await browserSubscription("b");
  await enable(app, a); await enable(app, b);
  const event = app.seed(Date.now() + 1), attempts = { a: 0, b: 0 };
  app.env.PUSH_FETCH = async url => {
    const key = url.endsWith("-a") ? "a" : "b"; attempts[key]++;
    return new Response(null, { status: key === "b" && attempts.b === 1 ? 503 : 201 });
  };
  await dispatchNotifications(app.env, event.created + 1);
  assert.equal(app.sqlite.prepare("SELECT push_at FROM owner_notifications").get().push_at, null);
  await dispatchNotifications(app.env, event.created + 120000);
  assert.deepEqual(attempts, { a: 1, b: 2 });
  const next = app.seed(Date.now() + 1);
  app.env.PUSH_FETCH = async () => new Response(null, { status: 410 });
  await dispatchNotifications(app.env, next.created + 1);
  assert.equal(app.sqlite.prepare("SELECT count(*) AS n FROM owner_push_subscriptions").get().n, 0);
});

test("Un abonnement récent ne reçoit pas les anciennes configurations et le cron minute ne lance pas l'entretien des sauvegardes", async t => {
  const app = setup(t); app.seed(Date.now() - 60000);
  await enable(app, await browserSubscription());
  app.env.PUSH_FETCH = async () => assert.fail("Une ancienne alerte ne doit pas être envoyée.");
  await dispatchNotifications(app.env);
  const object = new OwnerNotifications({}, app.env);
  assert.equal((await object.fetch(new Request("https://internal/dispatch"))).status, 404);
  assert.equal((await object.fetch(new Request("https://internal/dispatch", { method: "POST" }))).status, 200);
  let queued = 0, observed;
  app.env.OWNER_NOTIFICATIONS = { idFromName: value => value, get: () => ({ fetch: async () => { queued++; return new Response("{}"); } }) };
  await worker.scheduled({ cron: "* * * * *" }, app.env, { waitUntil: promise => { observed = promise; } });
  await observed; assert.equal(queued, 1);
});
