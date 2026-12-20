import {Pool,type PoolClient} from 'pg';
let pool:Pool|undefined;
export function db(){ if(!process.env.DATABASE_URL) throw new Error('Database not configured'); return pool??=new Pool({connectionString:process.env.DATABASE_URL,max:2,connectionTimeoutMillis:5000,idleTimeoutMillis:10000}); }
export async function tx<T>(fn:(c:PoolClient)=>Promise<T>, {rollbackOnly = false} = {}):Promise<T> {
 const c = await db().connect();
 try {
  await c.query('BEGIN');
  const result = await fn(c);
  await c.query(rollbackOnly ? 'ROLLBACK' : 'COMMIT');
  return result;
 } catch (error) {
  await c.query('ROLLBACK');
  throw error;
 } finally {
  c.release();
 }
}
