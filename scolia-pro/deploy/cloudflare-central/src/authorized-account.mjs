// Même périmètre pour l'autorisation initiale et la lecture transactionnelle.
export function authorizedAccount(db, claims) {
  return db.prepare(
    "SELECT u.role AS role FROM cloud_users AS u " +
    "JOIN cloud_schools AS s ON s.id = u.school_id " +
    "JOIN cloud_devices AS d ON d.school_id = u.school_id AND d.user_id = u.id " +
    "WHERE u.school_id = ? AND u.id = ? AND d.id = ? AND s.status = 'active' " +
    "AND u.enabled = 1 AND d.revoked_at IS NULL AND u.permission_revision = ? LIMIT 1"
  ).bind(claims.school_id, claims.sub, claims.device_id, claims.permission_revision);
}
