import {randomBytes,createHash,scrypt,timingSafeEqual} from 'node:crypto';
import {promisify} from 'node:util';
import {cookies} from 'next/headers';
import {cache} from 'react';
import {db} from './db';
import {platformEnabled,platformReady} from './platform-state';
const derive=promisify(scrypt);
export const cookieName=process.env.NODE_ENV==='production'?'__Host-scolia_session':'scolia_session';
export const digest=(s:string)=>createHash('sha256').update(s).digest('hex');
export const token=()=>randomBytes(32).toString('base64url');
export async function hashPassword(p:string){const salt=randomBytes(16).toString('hex');return salt+':'+(await derive(p,salt,64) as Buffer).toString('hex');}
export async function verifyPassword(p:string,h:string){const [salt,key]=h.split(':');if(!salt||!key||!/^[0-9a-f]{128}$/.test(key))return false;return timingSafeEqual(await derive(p,salt,64) as Buffer,Buffer.from(key,'hex'));}
export type Account={id:string;institution_id:string;role:string;name:string;email:string;institution_name:string;slug:string;institution_kind?:string;access_state?:string};
export const currentAccount=cache(async function currentAccount():Promise<Account|null>{const t=(await cookies()).get(cookieName)?.value;if(!t||!await platformReady())return null;const v3=platformEnabled();const {rows}=await db().query('SELECT a.id,a.institution_id,a.role,a.name,a.email,i.name AS institution_name,i.slug,i.kind AS institution_kind'+(v3?',i.access_state':'')+' FROM sessions s JOIN accounts a ON a.id=s.account_id AND a.institution_id=s.institution_id JOIN institutions i ON i.id=a.institution_id WHERE s.token_hash=$1 AND s.expires_at>now() AND a.active'+(v3?" AND i.access_state<>'suspended'":''),[digest(t)]);return rows[0]??null;});
export const sessionSeconds=(remember:boolean)=>remember?7*24*3600:8*3600;
export async function setSession(t:string,remember=false){(await cookies()).set(cookieName,t,{httpOnly:true,secure:process.env.NODE_ENV==='production',sameSite:'lax',path:'/',...(remember?{maxAge:sessionSeconds(true)}:{})});}
