import {tx} from './db';
import type {Account} from './auth';
import type {PoolClient} from 'pg';
export async function snapshotIdentities(c:PoolClient,i:string,p:string,rows:any[]){
 const {rows:identities}=await c.query("SELECT e.id,concat_ws(' ',l.nom,l.postnom,l.prenom) AS name FROM enrollments e JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id WHERE e.institution_id=$1 AND e.promotion_id=$2",[i,p]);
 const names=new Map(identities.map(r=>[r.id,r.name]));
 return rows.map(r=>({...r,identity:names.get(r.id)??null}));
}
export async function academicDocument(a:Account,p:string,period:string,enrollment?:string){
 return tx(async c=>{
 await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
 const i=a.institution_id;
 const {rows:[promo]}=await c.query('SELECT p.id,p.code,p.name,y.label AS year,s.kind,s.name AS institution FROM promotions p JOIN academic_years y ON y.institution_id=p.institution_id AND y.id=p.year_id JOIN institutions s ON s.id=p.institution_id WHERE p.institution_id=$1 AND p.id::text=$2',[i,p]);
 if(!promo)return null;
 let snapshot:any;
 if(['ITM','IEM'].includes(promo.kind)){
 const {rows:[r]}=await c.query("SELECT s.results,s.president,s.notes,s.closed_at::text AS closed_at,d.revision FROM deliberation_sessions d JOIN deliberation_snapshots s ON s.institution_id=d.institution_id AND s.session_id=d.id AND s.revision=d.revision WHERE d.institution_id=$1 AND d.promotion_id=$2 AND d.period=$3 AND d.status='Cloturee' AND s.reopened_at IS NULL",[i,p,period]);snapshot=r;
 }else if(promo.kind==='EPST'&&period==='Annuel'){
 const {rows:[r]}=await c.query("SELECT final_results AS results,final_closed_at::text AS closed_at FROM epst_sessions WHERE institution_id=$1 AND promotion_id=$2 AND status='Cloturee'",[i,p]);snapshot=r;
 }else if(promo.kind==='ESU'&&period==='Annuel'){
 const {rows:[r]}=await c.query("SELECT final_results AS results,final_at::text AS closed_at FROM lmd_sessions WHERE institution_id=$1 AND promotion_id=$2 AND status='Cloturee'",[i,p]);snapshot=r;
 }
 if(!snapshot||!Array.isArray(snapshot.results))return null;
 const rows=enrollment?snapshot.results.filter((r:any)=>r.id===enrollment):snapshot.results;
 if(!rows.length)return null;
 // Historical snapshots may lack frozen identities; never replace them silently with current names.
 return {promo,period,rows,closedAt:snapshot.closed_at,revision:snapshot.revision??null,president:snapshot.president??null,notes:snapshot.notes??null};
 });
}
export type AcademicDocument=NonNullable<Awaited<ReturnType<typeof academicDocument>>>;
