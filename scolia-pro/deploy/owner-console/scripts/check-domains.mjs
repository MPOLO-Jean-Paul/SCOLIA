import { OWNER_SERVICE_VERSION } from "../src/version.mjs";

const consoleBase = "https://" + (process.env.CF_OWNER_DOMAIN || "console.jp-services.org");
const publicBase = "https://" + (process.env.CF_OWNER_PUBLIC_DOMAIN || "scolia-pro-owner.jp-services.org");
const report = [];
async function read(url) {
  const response = await fetch(url, { redirect: "manual", signal: AbortSignal.timeout(15_000),
    headers: { "Cache-Control": "no-cache", "User-Agent": "SCOLIA-Domain-Check/" + OWNER_SERVICE_VERSION } });
  const text = await response.text();
  let data;
  try { data = JSON.parse(text); } catch { /* Un écran HTML Access n'est pas une réponse API. */ }
  return { response, data };
}
const health = await read(publicBase + "/health");
if (health.response.status !== 200 || health.data?.service !== "SCOLIA Pro Owner" || health.data?.version !== OWNER_SERVICE_VERSION)
  throw new Error("Le domaine public ne sert pas le Worker propriétaire " + OWNER_SERVICE_VERSION + " attendu.");
report.push({ route: publicBase + "/health", status: 200, service: health.data.service, version: health.data.version });
const notice = await read(publicBase + "/api/v1/notice");
if (notice.response.status !== 200 || typeof notice.data?.purpose !== "string" || notice.data?.service_url !== publicBase)
  throw new Error("La notice publique des écoles doit répondre en JSON sans connexion Access. Vérifier le routage et la protection de cette seule route publique.");
report.push({ route: publicBase + "/api/v1/notice", status: 200, public: true });
for (const path of ["/console", "/api/v1/owner/summary"]) {
  const { response, data } = await read(consoleBase + path);
  const target = response.headers.get("Location");
  let accessRedirect = false;
  if (target && [301, 302, 303, 307, 308].includes(response.status)) {
    const location = new URL(target, consoleBase);
    accessRedirect = location.protocol === "https:" && location.hostname.endsWith(".cloudflareaccess.com") && location.pathname.startsWith("/cdn-cgi/access/");
  }
  const workerDenial = [401, 403].includes(response.status) && typeof data?.error === "string" && /Access|propriétaire/.test(data.error);
  if (!accessRedirect && !workerDenial)
    throw new Error("La route propriétaire " + path + " ne présente pas la protection Access attendue (HTTP " + response.status + ").");
  report.push({ route: consoleBase + path, status: response.status, anonymousDenied: true });
}
console.log(JSON.stringify({ version: OWNER_SERVICE_VERSION, report }, null, 2));
