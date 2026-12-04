import { DatabaseSync } from "node:sqlite";
import { readFileSync, readdirSync } from "node:fs";

export function testDatabase() {
  const sqlite = new DatabaseSync(":memory:");
  sqlite.exec("PRAGMA foreign_keys=ON");
  const root = new URL("../../migrations/", import.meta.url);
  for (const name of readdirSync(root).filter(name => name.endsWith(".sql")).sort())
    sqlite.exec(readFileSync(new URL(name, root), "utf8"));
  function statement(sql, values = []) {
    return {
      bind: (...parameters) => statement(sql, parameters),
      first: async () => sqlite.prepare(sql).get(...values) ?? null,
      all: async () => ({ results: sqlite.prepare(sql).all(...values) }),
      run: async () => ({ meta: sqlite.prepare(sql).run(...values) })
    };
  }
  let queue = Promise.resolve();
  const db = { prepare: statement,
    batch(commands) {
      const work = queue.then(async () => {
        sqlite.exec("BEGIN IMMEDIATE");
        try {
          const results = [];
          for (const command of commands) results.push(await command.run());
          sqlite.exec("COMMIT");
          return results;
        } catch (error) { sqlite.exec("ROLLBACK"); throw error; }
      });
      queue = work.catch(() => {});
      return work;
    }
  };
  return { sqlite, db };
}
