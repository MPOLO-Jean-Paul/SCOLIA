import { deliverWebPush, notificationMessage, ownerPushRequest } from "./owner-push.mjs";

const selection = `SELECT n.*,s.name AS school_name,s.official_code,
  (SELECT app_version FROM server_devices WHERE school_id=s.id ORDER BY last_seen DESC LIMIT 1) AS app_version
  FROM owner_notifications n JOIN schools s ON s.id=n.school_id`;
const uuid = /^[a-f0-9]{8}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{4}-[a-f0-9]{12}$/i;

// Appelé seulement après les deux contrôles Access + jeton propriétaire du routeur.
export async function ownerNotificationRequest(request, env, url, helpers) {
  const { jsonBody, result, fail } = helpers;
  if (url.pathname.startsWith("/api/v1/owner/notifications/push"))
    return ownerPushRequest(request, env, url, helpers);
  if (request.method === "GET" && url.pathname === "/api/v1/owner/notifications") {
    const [rows, unread] = await Promise.all([
      env.OWNER_DB.prepare(selection + " ORDER BY n.created_at DESC,n.id DESC LIMIT 50").all(),
      env.OWNER_DB.prepare("SELECT count(*) AS total FROM owner_notifications WHERE read_at IS NULL").first()
    ]);
    return result({ notifications: rows.results.map(row => ({ ...notificationMessage(row), read_at: row.read_at })),
      unread: unread.total });
  }
  if (request.method === "POST" && url.pathname === "/api/v1/owner/notifications/read") {
    const body = await jsonBody(request);
    if (!Array.isArray(body?.ids) || body.ids.length < 1 || body.ids.length > 50 || !body.ids.every(id => typeof id === "string" && uuid.test(id)))
      return fail("Sélection de notifications invalide.", 400);
    const ids = [...new Set(body.ids)];
    await env.OWNER_DB.prepare("UPDATE owner_notifications SET read_at=coalesce(read_at,?) WHERE id IN (" + ids.map(() => "?").join(",") + ")")
      .bind(Date.now(), ...ids).run();
    return result({ read: ids.length });
  }
  return fail("Commande de notifications inconnue.", 404);
}

export async function dispatchNotifications(env, now = Date.now()) {
  const db = env.OWNER_DB;
  const rows = await db.prepare(selection + " WHERE n.push_at IS NULL AND n.next_delivery_at<=? ORDER BY n.created_at LIMIT 3")
    .bind(now).all();
  let delivered = 0;
  for (const row of rows.results) {
    // Réservation durable : les reprises cron et HTTP ne livrent jamais la même alerte simultanément.
    const lease = await db.prepare(`UPDATE owner_notifications SET delivery_attempts=delivery_attempts+1,next_delivery_at=?
      WHERE id=? AND push_at IS NULL AND next_delivery_at<=?`)
      .bind(now + 180000, row.id, now).run();
    if (lease.meta?.changes !== 1) continue;
    const complete = now - row.created_at > 86400000 || await deliverWebPush(env, row, notificationMessage(row));
    if (complete) {
      await db.prepare("UPDATE owner_notifications SET push_at=? WHERE id=?").bind(now, row.id).run();
      delivered++;
    } else {
      const delay = Math.min(3600000, 60000 * 2 ** Math.min(row.delivery_attempts, 6));
      await db.prepare("UPDATE owner_notifications SET next_delivery_at=? WHERE id=?").bind(now + delay, row.id).run();
    }
  }
  return { processed: rows.results.length, delivered };
}

// File privée Cloudflare : sérialisation et temps CPU adapté au chiffrement Web Push.
// Aucune route HTTP publique ne donne accès à cet objet.
export class OwnerNotifications {
  constructor(_ctx, env) { this.env = env; this.pending = Promise.resolve(); }
  async fetch(request) {
    if (request.method !== "POST" || new URL(request.url).pathname !== "/dispatch") return new Response(null, { status: 404 });
    const work = this.pending.then(() => dispatchNotifications(this.env));
    this.pending = work.catch(() => {});
    return Response.json(await work);
  }
}

export function queueNotificationDelivery(env, ctx) {
  if (!env.OWNER_NOTIFICATIONS || !ctx?.waitUntil) return;
  const queue = env.OWNER_NOTIFICATIONS.get(env.OWNER_NOTIFICATIONS.idFromName("school-registration"));
  ctx.waitUntil(queue.fetch("https://owner-notifications.internal/dispatch", { method: "POST" }).then(response => {
    if (!response.ok) console.error("Notification propriétaire : livraison à reprendre.");
  }).catch(() => console.error("Notification propriétaire : livraison à reprendre.")));
}
