import { buildPushPayload } from "@block65/webcrypto-web-push";

const setting = "notifications.vapid.v1";
const encode = bytes => btoa(String.fromCharCode(...bytes)).replace(/\+/g, "-").replace(/\//g, "_").replace(/=+$/, "");
export const decodePushKey = value => Uint8Array.from(atob(value.replace(/-/g, "+").replace(/_/g, "/")), c => c.charCodeAt(0));
const text = new TextEncoder();

async function secretKey(env) {
  const material = await crypto.subtle.digest("SHA-256", text.encode("SCOLIA.OwnerNotifications.v1|" + env.OWNER_ADMIN_TOKEN));
  return crypto.subtle.importKey("raw", material, "AES-GCM", false, ["encrypt", "decrypt"]);
}
async function seal(value, env) {
  const iv = crypto.getRandomValues(new Uint8Array(12));
  const data = await crypto.subtle.encrypt({ name: "AES-GCM", iv }, await secretKey(env), text.encode(JSON.stringify(value)));
  return "v1." + encode(iv) + "." + encode(new Uint8Array(data));
}
async function unseal(value, env) {
  const [version, iv, data] = value.split(".");
  if (version !== "v1" || !iv || !data) throw Error("Configuration de notifications inaccessible.");
  const decrypted = await crypto.subtle.decrypt({ name: "AES-GCM", iv: decodePushKey(iv) }, await secretKey(env), decodePushKey(data));
  return JSON.parse(new TextDecoder().decode(decrypted));
}

export async function vapidKeys(env, create = false) {
  let saved = await env.OWNER_DB.prepare("SELECT value FROM owner_settings WHERE key=?").bind(setting).first();
  if (!saved && create) {
    const pair = await crypto.subtle.generateKey({ name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
    const publicKey = encode(new Uint8Array(await crypto.subtle.exportKey("raw", pair.publicKey)));
    const privateKey = (await crypto.subtle.exportKey("jwk", pair.privateKey)).d;
    const keys = { subject: "mailto:contact@jp-services.org", publicKey, privateKey };
    await env.OWNER_DB.prepare("INSERT OR IGNORE INTO owner_settings(key,value,updated_at) VALUES(?,?,?)")
      .bind(setting, await seal(keys, env), Date.now()).run();
    saved = await env.OWNER_DB.prepare("SELECT value FROM owner_settings WHERE key=?").bind(setting).first();
  }
  return saved ? unseal(saved.value, env) : null;
}

export async function validatePushSubscription(input) {
  try {
    const subscription = input?.subscription;
    const endpoint = new URL(subscription?.endpoint);
    const host = endpoint.hostname.toLowerCase();
    const supported = host === "fcm.googleapis.com" || host === "push.services.mozilla.com"
      || host.endsWith(".push.services.mozilla.com") || host.endsWith(".notify.windows.com")
      || host === "web.push.apple.com" || host.endsWith(".push.apple.com");
    if (!supported || endpoint.protocol !== "https:" || endpoint.username || endpoint.password || endpoint.hash
        || endpoint.port && endpoint.port !== "443" || endpoint.href.length > 4096) return null;
    const publicKey = decodePushKey(subscription.keys.p256dh);
    const auth = decodePushKey(subscription.keys.auth);
    if (publicKey.length !== 65 || publicKey[0] !== 4 || auth.length !== 16) return null;
    await crypto.subtle.importKey("raw", publicKey, { name: "ECDH", namedCurve: "P-256" }, false, []);
    return { endpoint: endpoint.href, expirationTime: null,
      keys: { p256dh: subscription.keys.p256dh, auth: subscription.keys.auth } };
  } catch { return null; }
}

export async function ownerPushRequest(request, env, url, { jsonBody, sha, result, fail }) {
  if (request.method === "GET" && url.pathname.endsWith("/key")) {
    try {
      const keys = await vapidKeys(env, true);
      return result({ public_key: keys.publicKey });
    } catch { return fail("Les paramètres de notifications doivent être réactivés par JP-Services.", 503); }
  }
  if (request.method === "POST" && url.pathname === "/api/v1/owner/notifications/push") {
    const body = await jsonBody(request);
    const subscription = await validatePushSubscription(body);
    if (!subscription) return fail("Abonnement de notifications invalide ou fournisseur non pris en charge.", 400);
    const keys = await vapidKeys(env, true);
    if (body.public_key !== keys.publicKey) return fail("L’accès aux notifications a changé. Réactivez les alertes sur cet appareil.", 409);
    const id = await sha(subscription.endpoint);
    const saved = await env.OWNER_DB.prepare(`INSERT INTO owner_push_subscriptions(id,provider,subscription_ciphertext,created_at)
      SELECT ?,?,?,? WHERE (SELECT count(*) FROM owner_push_subscriptions)<8 OR EXISTS(SELECT 1 FROM owner_push_subscriptions WHERE id=?)
      ON CONFLICT(id) DO UPDATE SET subscription_ciphertext=excluded.subscription_ciphertext,failed_attempts=0`)
      .bind(id, new URL(subscription.endpoint).origin, await seal(subscription, env), Date.now(), id).run();
    if (!saved.meta?.changes)
      return fail("Huit appareils reçoivent déjà les alertes. Désactivez un ancien appareil avant d’en ajouter un autre.", 409);
    return result({ id, enabled: true }, 201);
  }
  const match = /^\/api\/v1\/owner\/notifications\/push\/([a-f0-9]{64})$/.exec(url.pathname);
  if (request.method === "DELETE" && match) {
    await env.OWNER_DB.prepare("DELETE FROM owner_push_subscriptions WHERE id=?").bind(match[1]).run();
    return result({ enabled: false });
  }
  return fail("Commande de notifications inconnue.", 404);
}

export function notificationMessage(row) {
  return { id: row.id, kind: row.kind, school_id: row.school_id, school_name: row.school_name,
    title: "SCOLIA · Nouvelle école configurée",
    body: row.school_name + (row.official_code ? " · " + row.official_code : "")
      + (row.app_version ? " · SCOLIA " + row.app_version : ""),
    url: "/console?school=" + encodeURIComponent(row.school_id) + "&notification=" + encodeURIComponent(row.id),
    created_at: row.created_at };
}

export async function deliverWebPush(env, notification, message) {
  const db = env.OWNER_DB;
  const subscriptions = await db.prepare("SELECT * FROM owner_push_subscriptions WHERE created_at<=? ORDER BY created_at LIMIT 8")
    .bind(notification.created_at).all();
  if (!subscriptions.results.length) return true;
  const keys = await vapidKeys(env);
  if (!keys) return false;
  let complete = true;
  for (const record of subscriptions.results) {
    const delivered = await db.prepare("SELECT 1 AS done FROM owner_notification_receipts WHERE notification_id=? AND subscription_id=?")
      .bind(notification.id, record.id).first();
    if (delivered) continue;
    try {
      const subscription = await unseal(record.subscription_ciphertext, env);
      const payload = await buildPushPayload({ data: message,
        options: { ttl: 86400, urgency: "normal", topic: notification.id.replace(/-/g, "").slice(0, 32) } }, subscription, keys);
      const response = await (env.PUSH_FETCH ?? fetch)(subscription.endpoint, { ...payload,
        // Workers accepte « manual » ; les réponses 3xx sont refusées comme les autres erreurs.
        redirect: "manual", signal: AbortSignal.timeout(12000) });
      if (response.status === 404 || response.status === 410) {
        await db.prepare("DELETE FROM owner_push_subscriptions WHERE id=?").bind(record.id).run();
        continue;
      }
      if (!response.ok) { complete = false; continue; }
      await db.batch([
        db.prepare("INSERT OR IGNORE INTO owner_notification_receipts(notification_id,subscription_id,delivered_at) VALUES(?,?,?)")
          .bind(notification.id, record.id, Date.now()),
        db.prepare("UPDATE owner_push_subscriptions SET last_success_at=?,failed_attempts=0 WHERE id=?")
          .bind(Date.now(), record.id)
      ]);
    } catch {
      complete = false;
      await db.prepare("UPDATE owner_push_subscriptions SET failed_attempts=failed_attempts+1 WHERE id=?")
        .bind(record.id).run();
    }
  }
  return complete;
}
