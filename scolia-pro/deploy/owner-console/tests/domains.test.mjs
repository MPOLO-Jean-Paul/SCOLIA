import test from "node:test";
import assert from "node:assert/strict";
import worker from "../src/index.mjs";
import { OWNER_SERVICE_VERSION } from "../src/version.mjs";

const env = { OWNER_DB: {}, OWNER_ACCESS_AUD: "audience-proprietaire-test-2026",
  OWNER_PUBLIC_ORIGIN: "https://scolia-pro-owner.jp-services.org" };

test("Le domaine public répond en JSON sans demander les identifiants de la console", async () => {
  const response = await worker.fetch(new Request(env.OWNER_PUBLIC_ORIGIN + "/api/v1/notice"), env, {});
  assert.equal(response.status, 200);
  const notice = await response.json();
  assert.equal(notice.service_url, env.OWNER_PUBLIC_ORIGIN);
  assert.equal(notice.service_version, OWNER_SERVICE_VERSION);
  assert.equal(typeof notice.purpose, "string");
});

test("La santé du Worker identifie la version sans exposer de secret", async () => {
  const response = await worker.fetch(new Request(env.OWNER_PUBLIC_ORIGIN + "/health"), env, {});
  const health = await response.json();
  assert.equal(health.service, "SCOLIA Pro Owner");
  assert.equal(health.version, OWNER_SERVICE_VERSION);
  assert.equal(health.mode, "metadata-only");
  assert.ok(!JSON.stringify(health).includes("TOKEN"));
});

test("Changer de domaine ne contourne pas Access sur les routes propriétaires", async () => {
  for (const host of ["console.jp-services.org", "scolia-pro-owner.jp-services.org"]) {
    for (const path of ["/console", "/api/v1/owner/summary"]) {
      const response = await worker.fetch(new Request("https://" + host + path, {
        headers: { "Cf-Access-Jwt-Assertion": "non-authentifie", Authorization: "Bearer faux" }
      }), env, {});
      assert.equal(response.status, 403);
    }
  }
});
