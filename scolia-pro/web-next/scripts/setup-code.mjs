// Trusted operator terminal only. Issue one grant; do not log raw codes to CI.
import pg from 'pg';
import {randomBytes,createHash} from 'node:crypto';
if(!process.env.DATABASE_URL)throw Error('DATABASE_URL manquant');
const db=new pg.Client({connectionString:process.env.DATABASE_URL});
await db.connect();
try{
 const code=randomBytes(32).toString('base64url');
 await db.query("INSERT INTO institution_setup_codes(token_hash,expires_at) VALUES($1,now()+interval '24 hours')",[createHash('sha256').update(code).digest('hex')]);
 console.log('Code de configuration à transmettre en privé (24 h, usage unique) : '+code);
}finally{await db.end();}
