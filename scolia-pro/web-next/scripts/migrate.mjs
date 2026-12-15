import pg from 'pg';
import {readFile,readdir} from 'node:fs/promises';
if(!process.env.DATABASE_URL) throw new Error('DATABASE_URL manquant');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});
await db.connect();
try {
 const dir=new URL('../db/',import.meta.url);
 await db.query("SELECT pg_advisory_lock(hashtext('scolia-web-migrations'))");
 await db.query('CREATE TABLE IF NOT EXISTS schema_migrations (filename text PRIMARY KEY, applied_at timestamptz DEFAULT now())');
 for(const name of (await readdir(dir)).filter(n=>/^\d+_.*\.sql$/.test(n)).sort()){
  if((await db.query('SELECT 1 FROM schema_migrations WHERE filename=$1',[name])).rowCount)continue;
  const sql=(await readFile(new URL(name,dir),'utf8')).replace(/^\s*BEGIN;\s*/i,'').replace(/\s*COMMIT;\s*$/i,'');
  await db.query('BEGIN');
  try{await db.query(sql);await db.query('INSERT INTO schema_migrations(filename) VALUES($1)',[name]);await db.query('COMMIT');console.log('Migration appliquée : '+name);}catch(e){await db.query('ROLLBACK');throw e;}
 }
}finally{await db.end();}
