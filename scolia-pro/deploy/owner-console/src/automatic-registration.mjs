import { cleanLabel, normalizeIp } from "./policy.mjs";

export const AUTOMATIC_NOTICE_VERSION = "2026-11-29";
const uuid = /^[0-9a-f]{8}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{4}-[0-9a-f]{12}$/i;
const installation = /^[a-zA-Z0-9_-]{16,96}$/;
const version = /^[0-9]{1,4}(?:\.[0-9]{1,4}){2,3}$/;
const platforms = new Set(["Android", "Windows", "Linux", "macOS", "Web", "Other"]);

export function parseInstallationMetadata(value) {
  const appVersion = cleanLabel(value?.app_version, 32);
  const platform = cleanLabel(value?.platform, 20);
  return {
    appVersion: version.test(appVersion) ? appVersion : null,
    platform: platforms.has(platform) ? platform : null,
    role: value?.device_role === "client" ? "client" : "server"
  };
}

export function parseAutomaticRegistration(value) {
  if (value?.mode !== "automatic" || value.notice_version !== AUTOMATIC_NOTICE_VERSION)
    return null;
  const school = parseSchoolIdentity(value);
  const deviceId = cleanLabel(value.installation_id, 96);
  const key = typeof value.registration_key === "string" ? value.registration_key : "";
  const device = cleanLabel(value.server_device_name, 70);
  if (!school || !installation.test(deviceId) || !/^[a-zA-Z0-9_-]{43}$/.test(key)
      || device.length < 2) return null;
  const metadata = parseInstallationMetadata(value);
  if (!metadata.appVersion || !metadata.platform) return null;
  // Projection explicite : aucun compte, mot de passe ou contenu scolaire ne peut être conservé ici.
  return { ...school, deviceId, key, device, ...metadata };
}

export function parseSchoolIdentity(value) {
  const id = cleanLabel(value?.school_id, 36).toLowerCase();
  const name = cleanLabel(value?.school_name, 140);
  if (!uuid.test(id) || !name.length) return null;
  return { id, name,
    officialCode: cleanLabel(value.official_code, 80) || null,
    shortName: cleanLabel(value.short_name, 50) || null,
    institutionType: cleanLabel(value.institution_type, 40) || null,
    country: cleanLabel(value.country, 80) || null,
    province: cleanLabel(value.province, 100) || null,
    city: cleanLabel(value.city, 100) || null,
    phone: cleanLabel(value.contact_phone, 60) || null,
    email: cleanLabel(value.contact_email, 160) || null };
}

async function consumeLimit(db, bucket, maximum, now) {
  const changed = await db.prepare(`INSERT INTO registration_limits(bucket,request_count,created_at)
    VALUES(?,1,?) ON CONFLICT(bucket) DO UPDATE SET request_count=request_count+1
    WHERE request_count<?`).bind(bucket, now, maximum).run();
  return Number(changed.meta?.changes) === 1;
}

export async function registerAutomatically(request, env, input, { sha, result, fail }) {
  const body = parseAutomaticRegistration(input);
  if (!body) return fail("Identification de l’établissement ou de son installation incomplète.", 400);
  const db = env.OWNER_DB;
  const now = Date.now();
  const installationHash = await sha(body.deviceId);
  const tokenHash = await sha(body.key);
  const lookup = () => db.prepare(`SELECT a.school_id,a.token_hash,s.local_school_id,t.revoked_at
    FROM automatic_registrations a JOIN schools s ON s.id=a.school_id
    JOIN school_tokens t ON t.token_hash=a.token_hash WHERE a.installation_hash=?`)
    .bind(installationHash).first();
  const existingResponse = existing => {
    if (existing.token_hash !== tokenHash || existing.local_school_id !== body.id)
      return fail("Cette installation possède déjà un enregistrement. Contactez JP-Services pour sa reprise.", 409);
    if (existing.revoked_at !== null)
      return fail("L’enregistrement de ce serveur a été révoqué. Une invitation de reprise est nécessaire.", 403);
    return result({ school_id: existing.school_id, school_token: body.key,
      registration_mode: "automatic", already_registered: true }, 200);
  };
  const existing = await lookup();
  if (existing) return existingResponse(existing);
  const claimed = await db.prepare("SELECT 1 AS registered FROM server_devices WHERE installation_hash=? LIMIT 1")
    .bind(installationHash).first();
  if (claimed) {
    const concurrent = await lookup();
    if (concurrent) return existingResponse(concurrent);
    return fail("Cette installation est déjà enregistrée. Utilisez son accès existant ou une invitation de reprise.", 409);
  }

  const hour = Math.floor(now / 3_600_000);
  const day = Math.floor(now / 86_400_000);
  const ipHash = await sha("registration|" + env.OWNER_ADMIN_TOKEN + "|"
    + (normalizeIp(request.headers.get("CF-Connecting-IP")) ?? "unknown"));
  if (!await consumeLimit(db, "ip-hour:" + ipHash + ":" + hour, 60, now)
      || !await consumeLimit(db, "ip-day:" + ipHash + ":" + day, 300, now)
      || !await consumeLimit(db, "global-day:" + day, 1500, now)) {
    return new Response(JSON.stringify({ error: "Enregistrement différé. SCOLIA réessaiera automatiquement." }),
      { status: 429, headers: { "Content-Type": "application/json; charset=utf-8",
        "Cache-Control": "no-store", "Retry-After": "3600" } });
  }

  const schoolId = crypto.randomUUID();
  try {
    await db.batch([
      db.prepare(`INSERT INTO schools(id,name,state,created_at,last_seen,consent_version,
        local_school_id,official_code,short_name,institution_type,country,province,city,
        contact_phone,contact_email,registration_mode)
        VALUES(?,?,'trial',?,?,?,?,?,?,?,?,?,?,?,?,'automatic')`)
        .bind(schoolId, body.name, now, now, AUTOMATIC_NOTICE_VERSION, body.id,
          body.officialCode, body.shortName, body.institutionType, body.country,
          body.province, body.city, body.phone, body.email),
      db.prepare("INSERT INTO school_tokens(token_hash,school_id,created_at) VALUES(?,?,?)")
        .bind(tokenHash, schoolId, now),
      db.prepare(`INSERT INTO automatic_registrations(installation_hash,token_hash,school_id,created_at)
        VALUES(?,?,?,?)`).bind(installationHash, tokenHash, schoolId, now),
      db.prepare(`INSERT INTO server_devices(school_id,installation_hash,device_name,first_seen,last_seen,
        last_ip,ip_seen_at,app_version,platform,device_role) VALUES(?,?,?,?,?,?,?,?,?,'server')`)
        .bind(schoolId, installationHash, body.device, now, now,
          normalizeIp(request.headers.get("CF-Connecting-IP")), now, body.appVersion, body.platform),
      db.prepare("INSERT INTO owner_audit(id,action,school_id,created_at) VALUES(?,?,?,?)")
        .bind(crypto.randomUUID(), "school_registered_automatically", schoolId, now),
      db.prepare(`INSERT INTO owner_notifications(id,kind,school_id,installation_hash,created_at)
        VALUES(?,'school_registered',?,?,?)`)
        .bind(crypto.randomUUID(), schoolId, installationHash, now)
    ]);
  } catch {
    // Deux requêtes identiques peuvent arriver ensemble après une coupure réseau.
    // La transaction perdante est annulée ; la première inscription reste la seule.
    const registered = await lookup();
    if (registered) return existingResponse(registered);
    return fail("L’enregistrement est temporairement indisponible. SCOLIA réessaiera automatiquement.", 503);
  }
  return result({ school_id: schoolId, school_token: body.key,
    registration_mode: "automatic", already_registered: false }, 201);
}
