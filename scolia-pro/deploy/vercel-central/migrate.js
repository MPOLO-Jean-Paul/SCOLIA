import { createHash } from "node:crypto";
import { readdir, readFile } from "node:fs/promises";
import { pathToFileURL } from "node:url";
import { createClient } from "@libsql/client";

const sharedDirectory = new URL("../cloudflare-central/migrations/", import.meta.url);

export async function migrate(client) {
  const foreignKeys = await client.execute("PRAGMA foreign_keys");
  if (foreignKeys.rows[0]?.foreign_keys !== 1)
    throw new Error("contraintes_reference_inactives");

  await client.execute(`CREATE TABLE IF NOT EXISTS scolia_vercel_migrations (
    name TEXT PRIMARY KEY,
    checksum TEXT NOT NULL
  )`);
  const names = (await readdir(sharedDirectory)).filter(name => /^\d{4}_[\w-]+\.sql$/.test(name)).sort();
  const files = names.map(name => ({ name, url: new URL(name, sharedDirectory) }));
  files.push({ name: "vercel-0001", url: new URL("./schema.sql", import.meta.url) });

  for (const file of files) {
    const sql = await readFile(file.url, "utf8");
    const checksum = createHash("sha256").update(sql).digest("hex");
    const tx = await client.transaction("write");
    try {
      const applied = await tx.execute({
        sql: "SELECT checksum FROM scolia_vercel_migrations WHERE name = ?",
        args: [file.name],
      });
      if (applied.rows.length) {
        if (applied.rows[0].checksum !== checksum)
          throw new Error("migration_deja_appliquee_modifiee:" + file.name);
      } else {
        await tx.executeMultiple(sql);
        await tx.execute({
          sql: "INSERT INTO scolia_vercel_migrations(name, checksum) VALUES (?, ?)",
          args: [file.name, checksum],
        });
      }
      await tx.commit();
    } finally {
      tx.close();
    }
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const url = process.env.TURSO_DATABASE_URL ?? "";
  const authToken = process.env.TURSO_AUTH_TOKEN;
  if (!url.startsWith("file:") || process.env.SCOLIA_VERIFICATION_LOCALE !== "1") {
    const remote = new URL(url);
    if (!["libsql:", "https:"].includes(remote.protocol) ||
        remote.username || remote.password || remote.search || remote.hash || !authToken)
      throw new Error("connexion_libsql_non_configuree");
  }
  const client = createClient({ url, authToken });
  try {
    await migrate(client);
    console.log("Schéma central vérifié.");
  } catch {
    console.error("Échec de la migration. Seules les transactions confirmées restent enregistrées.");
    process.exitCode = 1;
  } finally {
    client.close();
  }
}
