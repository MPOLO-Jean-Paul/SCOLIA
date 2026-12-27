import assert from "node:assert/strict";
import { pbkdf2Sync, randomBytes, randomUUID } from "node:crypto";
import { mkdtemp, rm } from "node:fs/promises";
import { tmpdir } from "node:os";
import { join } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { test } from "node:test";
import { createClient } from "@libsql/client";
import vercel from "../api/central.js";
import { createHandler, readConfiguration } from "./central.js";
import { migrate } from "./migrate.js";
import { bootstrap, readSchoolBackup } from "./bootstrap.js";

const password = "Recette-jeu-fictif-2027!";
const school = "test-school";
const userId = randomUUID();
const origin = "https://scolia-staging.example";
const authKey = randomBytes(32).toString("base64url");
const pairingKey = randomBytes(32).toString("base64url");
const json = response => response.json();

async function newDevice() {
  const key = await crypto.subtle.generateKey(
    { name: "ECDSA", namedCurve: "P-256" }, true, ["sign", "verify"]);
  const { crv, kty, x, y } = await crypto.subtle.exportKey("jwk", key.publicKey);
  return { id: randomUUID(), publicKey: { crv, kty, x, y }, privateKey: key.privateKey };
}

async function sign(device, text) {
  return Buffer.from(await crypto.subtle.sign(
    { name: "ECDSA", hash: "SHA-256" }, device.privateKey, new TextEncoder().encode(text))).toString("base64url");
}

function fixtureHash() {
  const salt = randomBytes(16);
  const header = Buffer.alloc(13);
  header[0] = 1;
  header.writeUInt32BE(2, 1);
  header.writeUInt32BE(100_000, 5);
  header.writeUInt32BE(16, 9);
  return Buffer.concat([header, salt, pbkdf2Sync(password, salt, 100_000, 32, "sha512")]).toString("base64");
}

async function fixture(t) {
  const dir = await mkdtemp(join(tmpdir(), "scolia-vercel-proof-"));
  const url = "file:" + join(dir, "central.db");
  let client = createClient({ url });
  t.after(async () => {
    client.close();
    await rm(dir, { recursive: true, force: true });
  });
  await migrate(client);
  await migrate(client);
  async function call(path, { token, body, headers = {}, method, beforeBatch } = {}) {
    if (token) headers = { ...headers, Authorization: "Bearer " + token };
    const database = beforeBatch ? {
      execute: statement => client.execute(statement),
      async batch(statements, mode) {
        await beforeBatch(client);
        return client.batch(statements, mode);
      },
    } : client;
    return createHandler(database, { authKey, pairingKey })(new Request(origin + path, {
      method: method ?? (body === undefined ? "GET" : "POST"),
      body: body === undefined ? undefined : JSON.stringify(body),
      headers: { "x-vercel-forwarded-for": "192.0.2.10", ...headers },
    }));
  }
  async function seed(id, device) {
    await client.batch([
      { sql: "INSERT INTO cloud_schools(id,display_name) VALUES (?,?)", args: [id, "École fictive"] },
      { sql: "INSERT INTO cloud_users(school_id,id,login_normalized,role,password_hash,must_change_password) VALUES (?,?,'RECETTE','Secretariat',?,0)",
        args: [id, userId, fixtureHash()] },
      { sql: "INSERT INTO cloud_devices(school_id,id,user_id,approved_by,public_key_jwk) VALUES (?,?,?,?,?)",
        args: [id, device.id, userId, userId, JSON.stringify(device.publicKey)] },
    ], "write");
  }
  async function session(device, id = school) {
    const nonce = randomBytes(32).toString("base64url");
    const issued = Math.floor(Date.now() / 1000);
    const signature = await sign(device, ["SCOLIA-SESSION-V1", id, device.id, nonce, issued].join("\n"));
    const response = await call("/v1/identity/session", {
      body: { school_id: id, device_id: device.id, nonce, issued_at: issued, signature },
    });
    assert.equal(response.status, 200);
    return (await response.json()).access_token;
  }
  return {
    call, seed, session,
    reopen() { client.close(); client = createClient({ url }); },
    execute: statement => client.execute(statement),
  };
}

test("La fonction reste fermée quand la base ou les secrets manquent", async () => {
  assert.equal((await vercel.fetch(new Request(origin + "/health"))).status, 503);
  const env = { TURSO_DATABASE_URL: "libsql://database.example", TURSO_AUTH_TOKEN: "test",
    SCOLIA_AUTH_HMAC_KEY: authKey, SCOLIA_PAIRING_AUTH_KEY: pairingKey };
  assert.equal(readConfiguration(env).authKey, authKey);
  assert.throws(() => readConfiguration({ ...env, SCOLIA_PAIRING_AUTH_KEY: authKey }));
  assert.throws(() => readConfiguration({ ...env, TURSO_DATABASE_URL: "libsql://database.example?tls=0" }));
});

test("Deux appareils jumelés partagent les écritures confirmées et reprennent après interruption", async t => {
  const db = await fixture(t);
  const first = await newDevice();
  const second = await newDevice();
  const otherSchool = await newDevice();
  await db.seed(school, first);
  await db.seed("another-school", otherSchool);
  assert.equal((await db.call("/api/central?route=health")).status, 200);
  assert.equal((await db.call("/v1/catalog/sections")).status, 401);
  const token = await db.session(first);
  const invite = await db.call("/v1/admin/devices/invite", { token, body: { target_user_id: userId } });
  assert.equal(invite.status, 201);
  const invitation = await json(invite);
  const thumbprint = Buffer.from(await crypto.subtle.digest("SHA-256",
    new TextEncoder().encode(JSON.stringify(second.publicKey)))).toString("base64url");
  const proof = await db.call("/v1/identity/pairing-proof", { body: {
    device_id: second.id, device_key_thumbprint: thumbprint, invitation_id: invitation.invitation_id,
    password, user_name: "RECETTE",
  } });
  assert.equal(proof.status, 200);
  const identity = await json(proof);
  const claims = JSON.parse(Buffer.from(identity.pairing_proof.split(".")[1], "base64url"));
  assert.equal(claims.school_id, school);
  assert.equal(claims.sub, userId);
  const challenge = ["SCOLIA-PAIR-V1", invitation.invitation_id, second.id, invitation.token].join("\n");
  const acceptance = { invitation_id: invitation.invitation_id, token: invitation.token, device_id: second.id,
    public_key_jwk: second.publicKey, device_signature: await sign(second, challenge) };
  const proofHeader = { "X-Scolia-Account-Proof": "Bearer " + identity.pairing_proof };
  assert.equal((await db.call("/v1/pair/accept", { body: acceptance, headers: proofHeader })).status, 201);
  assert.equal((await db.call("/v1/pair/accept", { body: acceptance, headers: proofHeader })).status, 409);

  const operation = {
    section_id: randomUUID(), operation_id: randomUUID(), code: "TEST", name: "Section fictive",
    is_active: true, expected_revision: 0,
  };
  const path = "/v1/catalog/sections";
  // Le premier appareil perd l'accusé. L'identifiant est celui de sa copie durable.
  assert.equal((await db.call(path, { token, body: operation })).status, 201);
  db.reopen();
  const received = await db.call(path, { token, body: operation });
  assert.equal(received.status, 200);
  const revision = (await json(received)).revision;
  assert.equal((await db.call(path, { token, body: { ...operation, name: "Autre saisie" } })).status, 409);

  const secondToken = await db.session(second);
  const sectionList = await json(await db.call("/api/central?route=v1/catalog/sections&limit=1", { token: secondToken }));
  assert.equal(sectionList.events.length, 1);
  assert.equal(sectionList.events[0].name, operation.name);
  assert.equal(sectionList.next, revision);
  const otherToken = await db.session(otherSchool, "another-school");
  assert.deepEqual((await json(await db.call(path + "?school_id=" + school, { token: otherToken }))).events, []);

  const update = name => ({ ...operation, operation_id: randomUUID(), name, expected_revision: revision });
  const outcomes = await Promise.all([
    db.call(path, { token, body: update("Édition du premier appareil") }),
    db.call(path, { token: secondToken, body: update("Édition du deuxième appareil") }),
  ]);
  assert.deepEqual(outcomes.map(result => result.status).sort(), [201, 409]);
  assert.equal((await json(await db.call(path + "?after=" + revision, { token: secondToken }))).events.length, 1);

  const calendarPath = "/v1/catalog/academic-years";
  const creation = { operation_id: randomUUID(), label: "2027-2028", start_month: 9, end_month: 6, last_on_time_day: 5 };
  assert.equal((await db.call(calendarPath, { token: secondToken, body: creation })).status, 201);
  const calendar = await json(await db.call(calendarPath, { token }));
  assert.equal(calendar.years[0].periods.length, 10);
  assert.equal(calendar.years[0].periods.find(period => period.month === 2).due_date, "2028-03-06");
  assert.equal((await db.call("/v1/admin/devices/revoke", { token, body: { device_id: second.id } })).status, 200);
  assert.equal((await db.call(path, { token: secondToken })).status, 401);
});

test("Une révocation entre l’autorisation initiale et la lecture n'expose aucune page", async t => {
  const db = await fixture(t);
  const device = await newDevice();
  await db.seed(school, device);
  const token = await db.session(device);
  const path = "/v1/catalog/sections";
  const operation = { section_id: randomUUID(), operation_id: randomUUID(), code: "SC",
    name: "Section fictive", is_active: true, expected_revision: 0 };
  assert.equal((await db.call(path, { token, body: operation })).status, 201);
  assert.equal((await json(await db.call(path, { token }))).events.length, 1);

  for (const route of [path, "/v1/catalog/academic-years",
    "/v1/catalog/promotions?year_id=" + randomUUID()]) {
    const current = await db.session(device);
    let checked = false;
    const response = await db.call(route, {
      token: current,
      beforeBatch: async connection => {
        checked = true;
        await connection.execute({
          sql: "UPDATE cloud_users SET permission_revision=permission_revision+1 WHERE school_id=? AND id=?",
          args: [school, userId],
        });
      },
    });
    assert.equal(checked, true);
    assert.equal(response.status, 401);
    assert.deepEqual(await json(response), { error: "authorization_changed" });
  }
});

test("La limite de provenance survit à une relance et ignore une provenance Cloudflare saisie par le client", async t => {
  const db = await fixture(t);
  const body = { school_id: school, device_id: "device", nonce: randomBytes(32).toString("base64url"),
    issued_at: Math.floor(Date.now() / 1000), signature: randomBytes(64).toString("base64url") };
  const ids = Array.from({ length: 61 }, (_, i) => "device-" + i);
  for (const id of ids.slice(0, 60))
    assert.equal((await db.call("/v1/identity/session", { body: { ...body, device_id: id } })).status, 401);
  db.reopen();
  assert.equal((await db.call("/v1/identity/session", { body: { ...body, device_id: ids.at(-1) },
    headers: { "CF-Connecting-IP": "192.0.2.20" } })).status, 429);
  assert.equal((await db.execute("SELECT hits FROM cloud_http_rate_limits WHERE scope = 'source'")).rows[0].hits, 60);
});

test("La préparation initiale lit la sauvegarde et publie un catalogue atomique pour l’école", async t => {
  const dir = await mkdtemp(join(tmpdir(), "scolia-vercel-import-"));
  const file = join(dir, "ecole.db");
  const client = createClient({ url: "file:" + join(dir, "central.db") });
  t.after(async () => {
    client.close();
    await rm(dir, { recursive: true, force: true });
  });
  const source = new DatabaseSync(file);
  const schoolId = randomUUID(), year = randomUUID(), section = randomUUID();
  try {
    source.exec(`
      CREATE TABLE Etablissement(Id, Name);
      CREATE TABLE Utilisateurs(Id, NormalizedUserName, PasswordHash, Role, IsActive, MustChangePassword, LockoutEndUtc);
      CREATE TABLE Sections(Id, Code, Name, IsActive);
      CREATE TABLE AnneesScolaires(Id, Label, StartDate, EndDate, Status, IsCurrent);
      CREATE TABLE Periodes(Id, AcademicYearId, "Order", Name, Month, CalendarYear, DueDate);
      CREATE TABLE Promotions(Id, AcademicYearId, SectionId, Code, Name, Level, Capacity, IsActive,
        SchoolCycleId, AcademicUnitId, NextPromotionCode);
    `);
    source.prepare("INSERT INTO Etablissement VALUES (?, 'Fictive')").run(schoolId.toUpperCase());
    source.prepare("INSERT INTO Utilisateurs VALUES (?, 'RECETTE', ?, 2, 1, 0, NULL)").run(userId.toUpperCase(), fixtureHash());
    source.prepare("INSERT INTO Sections VALUES (?, 'SCI', 'Sciences', 1)").run(section.toUpperCase());
    source.prepare("INSERT INTO AnneesScolaires VALUES (?, '2027-2028','2027-09-01','2028-06-30',1,1)").run(year);
    source.prepare("INSERT INTO Periodes VALUES (?, ?, 1, 'Septembre', 9, 2027, '2027-10-06')").run(randomUUID(), year);
    source.prepare("INSERT INTO Promotions VALUES (?, ?, ?, 'SCI1', 'Sciences 1', 1, 35, 1, NULL, NULL, NULL)")
      .run(randomUUID(), year, section);
  } finally {
    source.close();
  }

  const snapshot = readSchoolBackup(file, "recette");
  let invitation;
  const receive = data => { invitation = data; };
  await migrate(client);
  const preview = await bootstrap(client, snapshot, receive, { dryRun: true });
  assert.deepEqual(preview, { sections: 1, years: 1, periods: 1, promotions: 1 });
  assert.equal((await client.execute("SELECT COUNT(*) AS n FROM cloud_schools")).rows[0].n, 0);
  assert.equal(invitation, undefined);
  await assert.rejects(bootstrap(client, { ...snapshot,
    promotions: [{ ...snapshot.promotions[0], SectionId: randomUUID() }],
  }, receive));
  assert.equal((await client.execute("SELECT COUNT(*) AS n FROM cloud_schools")).rows[0].n, 0);
  await bootstrap(client, snapshot, receive);
  assert.equal((await client.execute("SELECT school_id FROM cloud_section_events")).rows[0].school_id, schoolId);
  const registration = (await client.execute("SELECT token_sha256 FROM cloud_device_invitations")).rows[0];
  assert.equal(registration.token_sha256.length, 64);
  assert.notEqual(registration.token_sha256, invitation.token);
  assert.equal((await client.execute("SELECT public_key_jwk FROM cloud_devices")).rows[0].public_key_jwk, null);
  await assert.rejects(bootstrap(client, snapshot, receive));
  assert.equal((await client.execute("SELECT COUNT(*) AS n FROM cloud_sections")).rows[0].n, 1);
});
