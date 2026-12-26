import { parseInstallationMetadata, parseSchoolIdentity } from "./automatic-registration.mjs";
import { normalizeIp } from "./policy.mjs";

export async function installationStatement(db, schoolId, event, input, request, now, sha) {
  const metadata = parseInstallationMetadata(input);
  const hash = await sha(event.deviceId);
  if (metadata.role === "client") {
    const observed = Math.min(now, event.occurredAt);
    return db.prepare(`INSERT INTO client_installations(school_id,installation_hash,device_name,
      app_version,platform,first_seen,last_seen) VALUES(?,?,?,?,?,?,?)
      ON CONFLICT(school_id,installation_hash) DO UPDATE SET
        device_name=CASE WHEN excluded.last_seen>=last_seen THEN excluded.device_name ELSE device_name END,
        app_version=CASE WHEN excluded.last_seen>=last_seen THEN coalesce(excluded.app_version,app_version) ELSE app_version END,
        platform=CASE WHEN excluded.last_seen>=last_seen THEN coalesce(excluded.platform,platform) ELSE platform END,
        first_seen=min(first_seen,excluded.first_seen),last_seen=max(last_seen,excluded.last_seen)`)
      .bind(schoolId, hash, event.device, metadata.appVersion, metadata.platform, observed, observed);
  }
  return db.prepare(`INSERT INTO server_devices(school_id,installation_hash,device_name,first_seen,last_seen,
    last_ip,ip_seen_at,app_version,platform) VALUES(?,?,?,?,?,?,?,?,?)
    ON CONFLICT(school_id,installation_hash) DO UPDATE SET
      device_name=excluded.device_name,last_seen=excluded.last_seen,
      last_ip=excluded.last_ip,ip_seen_at=excluded.ip_seen_at,
      app_version=coalesce(excluded.app_version,app_version),platform=coalesce(excluded.platform,platform)`)
    .bind(schoolId, hash, event.device, now, now, normalizeIp(request.headers.get("CF-Connecting-IP")),
      now, metadata.appVersion, metadata.platform);
}

export function schoolIdentityStatement(db, schoolId, input) {
  if (input?.device_role === "client") return null;
  const identity = parseSchoolIdentity(input?.school_identity);
  if (!identity) return null;
  return db.prepare(`UPDATE schools SET name=?,local_school_id=?,official_code=?,short_name=?,institution_type=?,
    country=?,province=?,city=?,contact_phone=?,contact_email=?
    WHERE id=? AND (local_school_id IS NULL OR local_school_id=?)`)
    .bind(identity.name, identity.id, identity.officialCode, identity.shortName, identity.institutionType,
      identity.country, identity.province, identity.city, identity.phone, identity.email, schoolId, identity.id);
}

export async function listInstallations(db, schoolId = null, limit = 500) {
  const rows = await db.prepare(`SELECT * FROM (
    SELECT s.id AS school_id,s.name AS school_name,s.local_school_id,s.official_code,
      d.installation_hash,d.device_name,d.app_version,d.platform,'server' AS device_role,
      d.first_seen,d.last_seen,d.last_ip AS public_ip,d.ip_seen_at AS public_ip_seen_at
    FROM server_devices d JOIN schools s ON s.id=d.school_id
    UNION ALL
    SELECT s.id AS school_id,s.name AS school_name,s.local_school_id,s.official_code,
      d.installation_hash,d.device_name,d.app_version,d.platform,'client' AS device_role,
      d.first_seen,d.last_seen,NULL AS public_ip,NULL AS public_ip_seen_at
    FROM client_installations d JOIN schools s ON s.id=d.school_id
    ) WHERE (? IS NULL OR school_id=?) ORDER BY last_seen DESC,installation_hash LIMIT ?`)
    .bind(schoolId, schoolId, Math.max(1, Math.min(limit, 500))).all();
  return rows.results.map(row => ({ ...row,
    status: row.device_role === "server" ? (row.last_seen >= Date.now() - 45 * 60000 ? "recent" : "not_recent") : "reported",
    local_ip: null, location: row.school_name }));
}
