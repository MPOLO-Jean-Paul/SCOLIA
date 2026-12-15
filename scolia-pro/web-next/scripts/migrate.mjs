import pg from 'pg';
import {readFile} from 'node:fs/promises';
if(!process.env.DATABASE_URL) throw new Error('DATABASE_URL manquant');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});
await db.connect();
try { await db.query(await readFile(new URL('../db/001_initial.sql',import.meta.url),'utf8')); console.log('Migration initiale appliquée.'); } finally {await db.end();}
