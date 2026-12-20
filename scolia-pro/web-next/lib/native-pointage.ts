import type {Account} from './auth';
import {tx} from './db';
import {staffDays} from './staff-attendance';

export async function nativePointage(account: Account) {
  return tx(async c => {
    await c.query('SET TRANSACTION ISOLATION LEVEL REPEATABLE READ READ ONLY');
    const institution = account.institution_id;
    const {rows:[context]} = await c.query(
      `WITH local_day AS (SELECT (now() AT TIME ZONE 'Africa/Lubumbashi')::date AS today)
       SELECT local_day.today::text,staff.id AS staff_id,
       concat_ws(' ',staff.nom,staff.postnom,staff.prenom) AS name,
       coalesce(staff.active AND staff.hire_date<=local_day.today
         AND (staff.exit_date IS NULL OR staff.exit_date>=local_day.today),false) AS available,
       zone.radius_m AS radius,
       EXISTS (SELECT FROM staff_attendance_marks m
         WHERE m.institution_id=$1 AND m.staff_id=staff.id AND m.day=local_day.today) AS recorded
       FROM local_day LEFT JOIN staff_members staff ON staff.institution_id=$1 AND staff.account_id=$2
       LEFT JOIN staff_geofences zone ON zone.institution_id=$1`,[institution,account.id]);
    const writable = account.access_state !== 'readonly';
    const day = context.staff_id
      ? (await staffDays(c,institution,context.staff_id,context.today,context.today))[0] : null;
    return {...context,day,writable,
      canConfigure:writable && account.role==='admin',
      canReadRegistry:['admin','secretary'].includes(account.role)};
  });
}
