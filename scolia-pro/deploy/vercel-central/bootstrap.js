import { createHash, randomBytes, randomUUID } from "node:crypto";
import { writeFile } from "node:fs/promises";
import { resolve } from "node:path";
import { DatabaseSync } from "node:sqlite";
import { pathToFileURL } from "node:url";
import { createClient } from "@libsql/client";

function uuid(value) {
  if (typeof value !== "string" || !/^[0-9a-f]{8}(?:-[0-9a-f]{4}){3}-[0-9a-f]{12}$/i.test(value) ||
      value === "00000000-0000-0000-0000-000000000000")
    throw new Error("identifiant_invalide");
  return value.toLowerCase();
}

const digest = content => createHash("sha256").update(content).digest("hex");

// Une sauvegarde source est seulement lue. Le résultat contient le catalogue
// et un compte existant explicitement choisi par l’opérateur.
export function readSchoolBackup(path, login) {
  if (!/^[A-Za-z0-9._-]{3,40}$/.test(login)) throw new Error("compte_invalide");
  const source = new DatabaseSync(path, { readOnly: true });
  try {
    source.exec("BEGIN");
    const schools = source.prepare("SELECT Id, Name FROM Etablissement LIMIT 2").all();
    if (schools.length !== 1) throw new Error("etablissement_ambigu");
    const account = source.prepare(`SELECT Id, NormalizedUserName, PasswordHash
      FROM Utilisateurs WHERE NormalizedUserName = ? AND Role = 2
      AND IsActive = 1 AND MustChangePassword = 0
      AND (LockoutEndUtc IS NULL OR datetime(LockoutEndUtc) <= datetime('now'))`).get(login.toUpperCase());
    if (!account?.PasswordHash) throw new Error("compte_gestion_non_eligible");
    return {
      school: schools[0],
      account,
      sections: source.prepare("SELECT Id, Code, Name, IsActive FROM Sections").all(),
      years: source.prepare("SELECT Id, Label, StartDate, EndDate, Status, IsCurrent FROM AnneesScolaires").all(),
      periods: source.prepare('SELECT Id, AcademicYearId, "Order", Name, Month, CalendarYear, DueDate FROM Periodes').all(),
      promotions: source.prepare(`SELECT Id, AcademicYearId, SectionId, Code, Name, Level, Capacity, IsActive,
        SchoolCycleId, AcademicUnitId, NextPromotionCode FROM Promotions`).all(),
    };
  } finally {
    source.close();
  }
}

export async function bootstrap(client, snapshot, saveInvitation, { dryRun = false } = {}) {
  const schoolId = uuid(snapshot.school.Id);
  const userId = uuid(snapshot.account.Id);
  const sourceDevice = "bootstrap-" + randomUUID();
  const invitationId = randomUUID();
  const token = randomBytes(32);
  const statements = [];
  function insert(sql, args) { statements.push({ sql, args }); }
  let tx;
  try {
    // L’unicité empêche une réimportation d’écraser une école déjà active.
    insert("INSERT INTO cloud_schools(id,display_name) VALUES (?,?)", [schoolId, snapshot.school.Name]);
    insert(`INSERT INTO cloud_users(school_id,id,login_normalized,role,password_hash,must_change_password)
      VALUES (?,?,?,'Secretariat',?,0)`, [schoolId, userId, snapshot.account.NormalizedUserName, snapshot.account.PasswordHash]);
    // Les événements historiques peuvent référencer l’import. Cet identifiant
    // sans clé publique ne peut jamais obtenir un jeton de session.
    insert("INSERT INTO cloud_devices(school_id,id,user_id,approved_by) VALUES (?,?,?,?)",
      [schoolId, sourceDevice, userId, userId]);
    for (const row of snapshot.sections) {
      const id = uuid(row.Id);
      insert(`INSERT INTO cloud_section_events(school_id,operation_id,section_id,actor_user_id,device_id,
        code,name,is_active,expected_revision,request_sha256) VALUES (?,?,?,?,?,?,?,?,0,?)`,
      [schoolId, randomUUID(), id, userId, sourceDevice, row.Code, row.Name, row.IsActive,
        digest(JSON.stringify({ section_id: id, code: row.Code, name: row.Name,
          is_active: row.IsActive, expected_revision: 0 }))]);
    }
    for (const row of snapshot.years)
      insert(`INSERT INTO cloud_academic_years(school_id,id,label,start_date,end_date,status,is_current)
        VALUES (?,?,?,?,?,?,?)`,
      [schoolId, uuid(row.Id), row.Label, row.StartDate, row.EndDate,
        ["Preparation", "Open", "Closed"][row.Status] ?? "", row.IsCurrent]);
    for (const row of snapshot.periods)
      insert(`INSERT INTO cloud_academic_periods(school_id,id,year_id,period_order,name,month,calendar_year,due_date)
        VALUES (?,?,?,?,?,?,?,?)`,
      [schoolId, uuid(row.Id), uuid(row.AcademicYearId), row.Order, row.Name, row.Month, row.CalendarYear, row.DueDate]);
    for (const row of snapshot.promotions)
      insert(`INSERT INTO cloud_promotions(school_id,id,year_id,section_id,code,name,level,capacity,is_active,
        school_cycle_id,academic_unit_id,next_promotion_code) VALUES (?,?,?,?,?,?,?,?,?,?,?,?)`,
      [schoolId, uuid(row.Id), uuid(row.AcademicYearId), row.SectionId === null ? null : uuid(row.SectionId),
        row.Code, row.Name, row.Level, row.Capacity, row.IsActive, row.SchoolCycleId === null ? null : uuid(row.SchoolCycleId),
        row.AcademicUnitId === null ? null : uuid(row.AcademicUnitId), row.NextPromotionCode]);

    if (!dryRun)
      insert(`INSERT INTO cloud_device_invitations(id,school_id,target_user_id,issued_by,token_sha256,expires_at)
        VALUES (?,?,?,?,?,unixepoch()+600)`, [invitationId, schoolId, userId, userId, digest(token)]);
    tx = await client.transaction("write");
    await tx.batch(statements);
    if (dryRun) {
      await tx.rollback();
    } else {
      await saveInvitation({ invitation_id: invitationId, token: token.toString("base64url") });
      await tx.commit();
    }
    return {
      sections: snapshot.sections.length, years: snapshot.years.length,
      periods: snapshot.periods.length, promotions: snapshot.promotions.length,
    };
  } finally {
    tx?.close();
    token.fill(0);
  }
}

if (process.argv[1] && import.meta.url === pathToFileURL(process.argv[1]).href) {
  const [source, login, action, invitationFile] = process.argv.slice(2);
  const dryRun = action === "--dry-run";
  if (!source || !login || (!dryRun && (action !== "--import" || !invitationFile))) {
    console.error("Indiquez une sauvegarde, un compte et --dry-run ou --import suivi du fichier privé d’invitation.");
    process.exitCode = 1;
  } else {
    let client;
    try {
      const url = new URL(process.env.TURSO_DATABASE_URL ?? "");
      const authToken = process.env.TURSO_AUTH_TOKEN;
      const local = url.protocol === "file:" && process.env.SCOLIA_VERIFICATION_LOCALE === "1";
      if ((!local && (!["libsql:", "https:"].includes(url.protocol) || !authToken)) ||
          url.username || url.password || url.search || url.hash)
        throw new Error("connexion_libsql_non_configuree");
      if (!dryRun && !local && process.env.SCOLIA_IMPORT_AUTORISE !== "1")
        throw new Error("import_non_autorise");
      client = createClient({ url: url.href, authToken });
      const result = await bootstrap(client, readSchoolBackup(source, login),
        async invitation => writeFile(resolve(invitationFile), JSON.stringify(invitation) + "\n",
          { flag: "wx", mode: 0o600 }), { dryRun });
      console.log(JSON.stringify({ simulation: dryRun, ...result }));
    } catch {
      console.error("Initialisation interrompue. Vérifiez le schéma, le compte éligible et l’absence d’une école déjà importée.");
      process.exitCode = 1;
    } finally {
      client?.close();
    }
  }
}
