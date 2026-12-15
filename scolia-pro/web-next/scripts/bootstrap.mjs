// Operator-only, trusted terminal. Creates institution and one-use admin invitation.
import pg from 'pg';
import {randomBytes,createHash} from 'node:crypto';
const [slug,name,kind,rawEmail]=process.argv.slice(2);
const email=rawEmail?.trim().toLowerCase();
if(!slug||!name||!['ITM','IEM','EPST','ESU'].includes(kind)||!email||!email.includes('@')||!process.env.DATABASE_URL) throw new Error('Usage: npm run bootstrap -- slug "Nom" ITM admin@example.org');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});
await db.connect();
try{
 await db.query('BEGIN');
 const {rows:[i]}=await db.query('INSERT INTO institutions(slug,name,kind) VALUES($1,$2,$3) RETURNING id',[slug,name,kind]);
 const token=randomBytes(32).toString('base64url');
 await db.query("INSERT INTO invitations(token_hash,institution_id,email,role,expires_at) VALUES($1,$2,$3,'admin',now()+interval '24 hours')",[createHash('sha256').update(token).digest('hex'),i.id,email]);
 await db.query('COMMIT'); console.log('Code à transmettre en privé (24 h, usage unique): '+token);
}catch(e){await db.query('ROLLBACK');throw e;}finally{await db.end();}
