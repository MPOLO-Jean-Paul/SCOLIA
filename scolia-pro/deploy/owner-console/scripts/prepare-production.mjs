import { writeFileSync } from "node:fs";
import { buildProductionConfig, provisionDatabase, provisionBucket, SCHOOL_DB_NAME } from "../src/production.mjs";

const {
  CLOUDFLARE_ACCOUNT_ID: accountId,
  CLOUDFLARE_API_TOKEN: apiToken,
  CF_OWNER_DOMAIN: domain,
  CF_OWNER_PUBLIC_DOMAIN: publicDomain,
  OWNER_ACCESS_AUD: audience,
  OWNER_ADMIN_TOKEN: adminToken
} = process.env;

if (!adminToken || adminToken.length < 32)
  throw new Error("Jeton propriétaire de production trop court ou absent.");
// Check domain and audience BEFORE creating any Cloudflare resource.
buildProductionConfig({
  databaseId:"11111111-1111-4111-8111-111111111111", domain, publicDomain, audience
});
const databaseId = await provisionDatabase({accountId,apiToken});
// A separate D1 for encrypted school sync. Never migrate commercial OWNER_DB into it.
const schoolDatabaseId = await provisionDatabase({accountId,apiToken,name:SCHOOL_DB_NAME});
// Le jeton API doit aussi permettre « Workers R2 Storage : Edit ».
const bucket = await provisionBucket({accountId,apiToken});
const config = buildProductionConfig({databaseId,schoolDatabaseId,domain,publicDomain,audience,
  turnAccountId: accountId, keepLegacyWorkersDev: !!publicDomain});
writeFileSync("wrangler.production.json", JSON.stringify(config,null,2)+"\n", {
  encoding:"utf8", mode:0o600
});
console.log("Configuration de déploiement générée, D1 propriétaire et D1 scolaire distinctes ; adresse : " +
  (domain.endsWith(".workers.dev") ? "workers.dev (pilote)" : "domaine personnalisé") + ".");
console.log("Domaine :",domain);
if (publicDomain) console.log("API publique des écoles : https://" + publicDomain);
console.log("Stockage des sauvegardes chiffrées (R2) :",bucket);
console.log("Le contrôle Cloudflare Access est obligatoire avant toute commande propriétaire.");
