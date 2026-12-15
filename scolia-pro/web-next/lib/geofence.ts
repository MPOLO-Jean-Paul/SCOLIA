import {verifyPassword,digest,type Account} from './auth';
import type {PoolClient} from 'pg';
type Fix={latitude:number;longitude:number;accuracy:number;measuredAt:number};
export function parseFix(b:Record<string,unknown>,now:number):Fix|null{
 const {latitude,longitude,accuracy,measuredAt}=b;
 if(typeof latitude!=='number'||typeof longitude!=='number'||typeof accuracy!=='number'||typeof measuredAt!=='number'||![latitude,longitude,accuracy,measuredAt].every(Number.isFinite)||latitude< -90||latitude>90||longitude< -180||longitude>180||accuracy<=0||accuracy>10000||measuredAt<now-30000||measuredAt>now+5000)return null;
 return {latitude,longitude,accuracy,measuredAt};
}
export function distanceMeters(a:number,b:number,c:number,d:number){
 const rad=Math.PI/180,dp=(c-a)*rad,dl=(d-b)*rad;
 const h=Math.sin(dp/2)**2+Math.cos(a*rad)*Math.cos(c*rad)*Math.sin(dl/2)**2;
 return 6371008.8*2*Math.asin(Math.sqrt(Math.min(1,Math.max(0,h))));
}
export async function configureGeofence(c:PoolClient,i:string,a:Account,b:Record<string,unknown>){
 if(a.role!=='admin')return {status:403,error:'Configuration réservée à l’administrateur.'};
 const fix=parseFix(b,Date.now()),radius=b.radius;
 if(!fix||typeof radius!=='number'||!Number.isInteger(radius)||radius<15||radius>50)return {status:400,error:'Position récente et rayon entier de 15 à 50 mètres requis.'};
 if(fix.accuracy>Math.min(15,radius/3))return {status:409,error:'Position de l’établissement trop imprécise. Réessayez à ciel ouvert.'};
 if(b.confirm!=='yes')return {status:400,error:'Confirmez le point de référence de l’établissement.'};
 const password=typeof b.password==='string'&&b.password.length<=128?b.password:'',key=digest('staff-geofence|'+i+'|'+a.id);
 const {rows:[lim]}=await c.query("INSERT INTO login_limits(key,window_start,attempts) VALUES($1,now(),1) ON CONFLICT(key) DO UPDATE SET attempts=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN 1 ELSE login_limits.attempts+1 END,window_start=CASE WHEN login_limits.window_start<now()-interval '15 minutes' THEN now() ELSE login_limits.window_start END RETURNING attempts",[key]);
 if(lim.attempts>5)return {status:429,error:'Réessayez dans 15 minutes.'};
 const {rows:[actor]}=await c.query("SELECT password_hash FROM accounts WHERE institution_id=$1 AND id=$2 AND active AND role='admin'",[i,a.id]);
 if(!actor||!password||!await verifyPassword(password,actor.password_hash))return {status:403,error:'Mot de passe incorrect.'};
 await c.query('DELETE FROM login_limits WHERE key=$1',[key]);
 const {rows:[g]}=await c.query('INSERT INTO staff_geofences(institution_id,latitude,longitude,radius_m,center_accuracy_m,configured_by) VALUES($1,$2,$3,$4,$5,$6) ON CONFLICT(institution_id) DO UPDATE SET latitude=excluded.latitude,longitude=excluded.longitude,radius_m=excluded.radius_m,center_accuracy_m=excluded.center_accuracy_m,configured_by=excluded.configured_by,configured_at=clock_timestamp(),revision=staff_geofences.revision+1 RETURNING revision',[i,fix.latitude,fix.longitude,radius,fix.accuracy,a.id]);
 await c.query('INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,$3,$4)',[i,a.id,'staff-geofence-configure',i+':revision:'+g.revision+':radius:'+radius]);
 return {status:200};
}
export async function verifyGeofence(c:PoolClient,i:string,b:Record<string,unknown>){
 const {rows:[g]}=await c.query('SELECT latitude,longitude,radius_m,center_accuracy_m,revision FROM staff_geofences WHERE institution_id=$1',[i]);
 if(!g)return {status:409,error:'L’administrateur doit configurer la zone de pointage.'};
 const fix=parseFix(b,Date.now());
 if(!fix)return {status:400,error:'Localisation récente et valide requise. Activez la localisation précise.'};
 const distance=distanceMeters(g.latitude,g.longitude,fix.latitude,fix.longitude);
 if(distance>g.radius_m)return {status:403,error:'Vous êtes hors de la zone de pointage.'};
 if(distance+fix.accuracy+g.center_accuracy_m>g.radius_m)return {status:403,error:'Position trop imprécise ou trop proche de la limite. Rapprochez-vous du point de référence et réessayez.'};
 return {status:200,proof:{distance,accuracy:fix.accuracy,centerAccuracy:g.center_accuracy_m,radius:g.radius_m,revision:g.revision}};
}
