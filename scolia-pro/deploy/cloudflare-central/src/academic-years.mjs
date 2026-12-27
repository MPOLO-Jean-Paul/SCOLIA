const uuid = /^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/;
const labelPattern = /^([0-9]{4})-([0-9]{4})$/;
const maxBodySize = 1024;

function reply(status, body) {
  return new Response(JSON.stringify(body), {
    status,
    headers: {
      "Content-Type": "application/json; charset=utf-8",
      "Cache-Control": "no-store",
      "X-Content-Type-Options": "nosniff",
    },
  });
}

async function readCommand(request) {
  const reader = request.body?.getReader();
  if (!reader) return null;
  try {
    const bytes = new Uint8Array(maxBodySize);
    let size = 0;
    for (;;) {
      const { done, value } = await reader.read();
      if (done) break;
      if (size + value.length > maxBodySize) {
        await reader.cancel();
        return null;
      }
      bytes.set(value, size);
      size += value.length;
    }
    const body = JSON.parse(new TextDecoder("utf-8", { fatal: true }).decode(bytes.subarray(0, size)));
    if (!body || Object.keys(body).sort().join(",") !== "end_month,label,last_on_time_day,operation_id,start_month")
      return null;
    const { operation_id, label, start_month, end_month, last_on_time_day } = body;
    const parts = typeof label === "string" && labelPattern.exec(label);
    const between = (value, maximum) => Number.isInteger(value) && value >= 1 && value <= maximum;
    if (!parts || Number(parts[1]) < 2000 || Number(parts[1]) > 2199 || Number(parts[2]) !== Number(parts[1]) + 1 ||
        typeof operation_id !== "string" || !uuid.test(operation_id) || operation_id === "00000000-0000-0000-0000-000000000000" ||
        !between(start_month, 12) || !between(end_month, 12) || !between(last_on_time_day, 28)) return null;
    return { operation_id, label, start_month, end_month, last_on_time_day };
  } catch { return null; }
  finally { reader.releaseLock(); }
}

async function readReceipt(db, user, command, hash, replayed) {
  const existing = await db.prepare(
    "SELECT request_sha256 FROM cloud_operations WHERE school_id=? AND operation_id=? AND actor_user_id=? " +
    "AND device_id=? AND operation_kind='academic_year_create' AND outcome='applied'"
  ).bind(user.school_id, command.operation_id, user.sub, user.device_id).first();
  if (!existing) return null;
  if (existing.request_sha256 !== hash) return reply(409, { error: "operation_id_already_used" });
  return reply(replayed ? 200 : 201, { status: "applied", school_id: user.school_id,
    operation_id: command.operation_id, year_id: command.operation_id });
}

export async function createAcademicYear(request, env, user) {
  const command = await readCommand(request);
  if (!command) return reply(400, { error: "invalid_calendar" });
  const content = new TextEncoder().encode(JSON.stringify(command));
  const bytes = new Uint8Array(await crypto.subtle.digest("SHA-256", content));
  const hash = Array.from(bytes, byte => byte.toString(16).padStart(2, "0")).join("");
  const previous = await readReceipt(env.DB, user, command, hash, true);
  if (previous) return previous;

  try {
    const inserted = await env.DB.prepare(
      "INSERT INTO cloud_academic_year_creations(school_id,operation_id,actor_user_id,device_id,label," +
      "start_month,end_month,last_on_time_day,request_sha256) SELECT ?,?,?,?,?,?,?,?,? WHERE EXISTS (" +
      "SELECT 1 FROM cloud_users u JOIN cloud_devices d ON d.school_id=u.school_id AND d.user_id=u.id " +
      "JOIN cloud_schools s ON s.id=u.school_id WHERE u.school_id=? AND u.id=? AND d.id=? AND d.revoked_at IS NULL " +
      "AND u.enabled=1 AND u.must_change_password=0 AND u.permission_revision=? AND lower(u.role)=? AND s.status='active')"
    ).bind(user.school_id, command.operation_id, user.sub, user.device_id, command.label,
      command.start_month, command.end_month, command.last_on_time_day, hash,
      user.school_id, user.sub, user.device_id, user.permission_revision, user.role).run();
    if (inserted.meta?.changes === 0) return reply(403, { error: "authorization_changed" });
    return await readReceipt(env.DB, user, command, hash, false) ?? reply(503, { error: "temporarily_unavailable" });
  } catch (exception) {
    // Un accusé perdu ou un double envoi simultané ne crée pas une seconde année.
    const replay = await readReceipt(env.DB, user, command, hash, true);
    if (replay) return replay;
    if (String(exception?.message).includes("UNIQUE constraint failed"))
      return reply(409, { error: "academic_year_conflict" });
    return reply(503, { error: "temporarily_unavailable" });
  }
}
