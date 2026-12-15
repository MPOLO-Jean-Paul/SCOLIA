import {Pool,type PoolClient} from 'pg';
let pool:Pool|undefined;
export function db(){ if(!process.env.DATABASE_URL) throw new Error('Database not configured'); return pool??=new Pool({connectionString:process.env.DATABASE_URL,max:2,connectionTimeoutMillis:5000,idleTimeoutMillis:10000}); }
export async function tx<T>(fn:(c:PoolClient)=>Promise<T>):Promise<T>{const c=await db().connect();try{await c.query('BEGIN');const out=await fn(c);await c.query('COMMIT');return out;}catch(e){await c.query('ROLLBACK');throw e;}finally{c.release();}}
