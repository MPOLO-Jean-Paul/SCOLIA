import {tx} from './db';
import type {Account} from './auth';
import {cashSituation} from './cash';
export async function dashboard(a:Account){
 return tx(async c=>{
 await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
 const i=a.institution_id,finance=['admin','accountant','promoter'].includes(a.role),schoolwide=['admin','secretary','promoter'].includes(a.role);
 const {rows:[school]}=await c.query("SELECT kind,currency_symbol,(now() AT TIME ZONE 'Africa/Lubumbashi')::date::text AS today FROM institutions WHERE id=$1",[i]);
 const {rows:[year]}=await c.query('SELECT id,label FROM academic_years WHERE institution_id=$1 AND is_current',[i]);
 const {rows:[self]}=await c.query("SELECT m.id,EXISTS(SELECT 1 FROM staff_attendance_marks t WHERE t.institution_id=m.institution_id AND t.staff_id=m.id AND t.day=$3 AND t.kind='Entree') AS present,EXISTS(SELECT 1 FROM staff_attendance_marks t WHERE t.institution_id=m.institution_id AND t.staff_id=m.id AND t.day=$3 AND t.kind='Absent') AS absent FROM staff_members m WHERE m.institution_id=$1 AND m.account_id=$2 AND m.active",[i,a.id,school.today]);
 const {rows:[teaching]}=a.role==='teacher'&&year&&self?await c.query("SELECT count(DISTINCT co.id)::int AS courses,count(DISTINCT co.promotion_id)::int AS promotions FROM course_assignments ca JOIN courses co ON co.institution_id=ca.institution_id AND co.id=ca.course_id WHERE ca.institution_id=$1 AND ca.staff_id=$2 AND ca.ended_on IS NULL AND co.active AND co.year_id=$3",[i,self.id,year.id]):{rows:[]};
 const {rows:classes}=schoolwide&&year?await c.query("SELECT p.id,p.code,p.name,count(e.id)::int AS total,count(e.id) FILTER(WHERE l.gender='F')::int AS girls,count(e.id) FILTER(WHERE l.gender='M')::int AS boys FROM promotions p LEFT JOIN enrollments e ON e.institution_id=p.institution_id AND e.promotion_id=p.id AND e.status='Actif' LEFT JOIN learners l ON l.institution_id=e.institution_id AND l.id=e.learner_id WHERE p.institution_id=$1 AND p.year_id=$2 AND p.active GROUP BY p.id,p.code,p.name ORDER BY p.code",[i,year.id]):{rows:[]};
 const {rows:[academic]}=schoolwide&&year?await c.query(`SELECT
 (SELECT count(*)::int FROM staff_members WHERE institution_id=$1 AND active AND hire_date<=$3::date AND (exit_date IS NULL OR exit_date>=$3::date)) AS staff,
 (SELECT count(*)::int FROM attendance_days d WHERE d.institution_id=$1 AND d.year_id=$2 AND d.day=$3::date) AS confirmed,
 (SELECT count(*)::int FROM learner_attendance_status v JOIN promotions p ON p.institution_id=v.institution_id AND p.id=v.promotion_id WHERE v.institution_id=$1 AND p.year_id=$2 AND v.day=$3::date AND v.status='Absent') AS absent,
 (SELECT count(*)::int FROM deliberation_sessions d WHERE d.institution_id=$1 AND d.year_id=$2 AND d.period='Annuel' AND d.status='Cloturee')+
 (SELECT count(*)::int FROM epst_sessions d JOIN promotions p ON p.institution_id=d.institution_id AND p.id=d.promotion_id WHERE d.institution_id=$1 AND p.year_id=$2 AND d.status='Cloturee')+
 (SELECT count(*)::int FROM lmd_sessions d JOIN promotions p ON p.institution_id=d.institution_id AND p.id=d.promotion_id WHERE d.institution_id=$1 AND p.year_id=$2 AND d.status='Cloturee') AS closed_classes`,[i,year.id,school.today]):{rows:[]};
 const {rows:[dues]}=finance&&year?await c.query(`SELECT coalesce(sum(f.amount),0)::text AS expected,coalesce(sum(f.paid),0)::text AS allocated,
 coalesce(sum(f.covered),0)::text AS covered,coalesce(sum(f.remaining),0)::text AS remaining,
 coalesce(sum(f.remaining) FILTER(WHERE f.due_date<=$3::date),0)::text AS overdue,
 count(DISTINCT e.id) FILTER(WHERE f.remaining>0 AND f.due_date<=$3::date)::int AS debtors
 FROM enrollment_fee_lines f JOIN enrollments e ON e.institution_id=f.institution_id AND e.id=f.enrollment_id
 WHERE f.institution_id=$1 AND e.year_id=$2 AND e.status='Actif'`,[i,year.id,school.today]):{rows:[]};
 const {rows:months}=finance?await c.query(`WITH months AS (SELECT d::date AS month FROM generate_series(date_trunc('month',$2::date::timestamp)-interval '5 months',date_trunc('month',$2::date::timestamp),interval '1 month') d),
 income AS (SELECT date_trunc('month',payment_date::timestamp)::date AS month,sum(amount) AS total FROM receipts WHERE institution_id=$1 AND status='Valide' AND payment_date BETWEEN (SELECT min(month) FROM months) AND $2::date GROUP BY 1),
 costs AS (SELECT date_trunc('month',expense_date::timestamp)::date AS month,sum(amount) AS total FROM expenses WHERE institution_id=$1 AND status='Valide' AND expense_date BETWEEN (SELECT min(month) FROM months) AND $2::date GROUP BY 1)
 SELECT to_char(m.month,'YYYY-MM') AS month,coalesce(r.total,0)::text AS receipts,coalesce(e.total,0)::text AS expenses FROM months m LEFT JOIN income r USING(month) LEFT JOIN costs e USING(month) ORDER BY m.month`,[i,school.today]):{rows:[]};
 const cash=finance?await cashSituation(c,i,school.today):null;
 return {school,year,self,teaching,classes,academic,dues,months,cash,finance,schoolwide};
 });
}
