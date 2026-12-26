import { isIP } from "node:net";
import { handleRequest } from "../cloudflare-central/src/index.mjs";

const json = (data, status = 200) => Response.json(data, {
  status,
  headers: { "Cache-Control": "no-store", "X-Content-Type-Options": "nosniff" },
});

export const serviceUnavailable = () => json({ error: "temporarily_unavailable" }, 503);

function isSigningKey(key) {
  if (typeof key !== "string" || !/^[A-Za-z0-9_-]{43,256}$/.test(key)) return false;
  const bytes = Buffer.from(key, "base64url");
  return bytes.length >= 32 && bytes.toString("base64url") === key;
}

export function readConfiguration(env) {
  const url = new URL(env.TURSO_DATABASE_URL ?? "");
  const authToken = env.TURSO_AUTH_TOKEN;
  const authKey = env.SCOLIA_AUTH_HMAC_KEY;
  const pairingKey = env.SCOLIA_PAIRING_AUTH_KEY;
  if (!["libsql:", "https:"].includes(url.protocol) || !url.hostname ||
      url.username || url.password || url.search || url.hash ||
      typeof authToken !== "string" || !authToken.trim() ||
      !isSigningKey(authKey) || !isSigningKey(pairingKey) || authKey === pairingKey)
    throw new Error("configuration_invalide");
  return { url: url.href, authToken, authKey, pairingKey };
}

// Le protocole partagé utilise les instructions SQLite paramétrées de D1.
// Un lot de lecture doit lire ses pages et sa révision au même instant.
function centralDatabase(client) {
  const statement = (sql, args) => {
    const query = { sql, args };
    const execute = () => client.execute(query);
    return {
      query,
      bind: (...values) => statement(sql, values),
      first: async () => (await execute()).rows[0] ?? null,
      all: async () => ({ results: (await execute()).rows }),
      run: async () => ({ meta: { changes: (await execute()).rowsAffected } }),
    };
  };
  return {
    prepare: sql => statement(sql, []),
    async batch(statements) {
      const results = await client.batch(statements.map(item => item.query), "read");
      return results.map(result => ({ results: result.rows }));
    },
  };
}

function rateLimiter(client, scope, limit) {
  return {
    async limit({ key }) {
      const result = await client.execute({
        sql: `INSERT INTO cloud_http_rate_limits(scope, subject, window, hits)
          VALUES (?, ?, unixepoch() / 60, 1)
          ON CONFLICT (scope, subject) DO UPDATE SET
            hits = CASE WHEN window = excluded.window THEN hits + 1 ELSE 1 END,
            window = excluded.window
          WHERE window < excluded.window OR (window = excluded.window AND hits < ?)
          RETURNING hits`,
        args: [scope, key, limit],
      });
      return { success: result.rows.length === 1 };
    },
  };
}

export function createHandler(client, { authKey, pairingKey }) {
  let schemaVerified = false;
  const env = {
    DB: centralDatabase(client),
    SCOLIA_AUTH_HMAC_KEY: authKey,
    SCOLIA_PAIRING_AUTH_KEY: pairingKey,
    SCOLIA_LOGIN_RATE_LIMITER: rateLimiter(client, "identity", 12),
    SCOLIA_LOGIN_SOURCE_LIMITER: rateLimiter(client, "source", 60),
  };

  return async request => {
    const url = new URL(request.url);
    if (url.pathname === "/api/central") {
      const route = url.searchParams.get("route") ?? "";
      if (route !== "health" && !route.startsWith("v1/")) return json({ error: "not_found" }, 404);
      url.pathname = "/" + route;
    }
    url.searchParams.delete("route");

    try {
      if (!schemaVerified) {
        // Vérifier aussi que les migrations et les contraintes attendues sont actives.
        const result = await client.execute("PRAGMA foreign_keys");
        const schema = await client.execute("SELECT version FROM scolia_vercel_schema WHERE version = 1");
        schemaVerified = result.rows[0]?.foreign_keys === 1 && schema.rows.length === 1;
      }
      if (!schemaVerified) return serviceUnavailable();
      if (request.method === "GET" && url.pathname === "/health")
        return json({ service: "SCOLIA central Vercel", status: "ready" });

      const incoming = new Request(url, request);
      // Ce champ est renseigné par Vercel. Un en-tête Cloudflare envoyé par
      // le client ne doit pas permettre de changer sa clé de limitation.
      const source = incoming.headers.get("x-vercel-forwarded-for")?.trim() ?? "";
      incoming.headers.set("CF-Connecting-IP", isIP(source) ? source : "unknown");
      return await handleRequest(incoming, env);
    } catch {
      return serviceUnavailable();
    }
  };
}
