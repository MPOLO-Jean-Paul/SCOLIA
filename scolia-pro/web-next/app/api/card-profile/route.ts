import {NextRequest} from 'next/server';
import sharp from 'sharp';
import {currentAccount} from '../../../lib/auth';
import {tx} from '../../../lib/db';
export const runtime='nodejs';
const reply=(error:string,status:number)=>Response.json({error},{status,headers:{'Cache-Control':'no-store'}});
export async function POST(req:NextRequest){
 const a=await currentAccount();if(!a)return reply('Connexion requise',401);if(a.access_state==='readonly')return reply('Votre établissement est en lecture seule.',423);if(a.role!=='admin'||req.headers.get('origin')!==req.nextUrl.origin)return reply('Accès refusé',403);
 if(!req.headers.get('content-type')?.startsWith('multipart/form-data'))return reply('Format invalide',400);
 if(Number(req.headers.get('content-length')??0)>2200000)return reply('Fichier trop volumineux',413);
 try{
 const raw=await req.arrayBuffer();if(raw.byteLength>2200000)return reply('Fichier trop volumineux',413);
 const fields=await new Response(raw,{headers:{'Content-Type':req.headers.get('content-type')!}}).formData();
 const keys=['institute','ministry','direction','division','address','city_zone','country','email','website'] as const;
 const values=keys.map(k=>{const v=fields.get(k);if(typeof v!=='string'||v.length>180||/[\r\n\x00-\x1f]/.test(v))throw Error('invalid');return v.trim();});
 const file=fields.get('logo');let png:Buffer|undefined;
 if(file instanceof File&&file.size){
 if(file.size>2000000||!['image/png','image/jpeg','image/webp'].includes(file.type))return reply('Logo PNG, JPEG ou WebP de 2 Mo maximum',400);
 const im=sharp(Buffer.from(await file.arrayBuffer()),{limitInputPixels:16000000,failOn:'error'});const meta=await im.metadata();if(!['png','jpeg','webp'].includes(meta.format??''))return reply('Image invalide',400);
 png=await im.rotate().resize(512,512,{fit:'inside',withoutEnlargement:true}).png().toBuffer();if(png.length>1048576)return reply('Logo trop volumineux',413);
 }
 const ok=await tx(async c=>{await c.query('SELECT id FROM institutions WHERE id=$1 FOR UPDATE',[a.institution_id]);const {rows:[old]}=await c.query('SELECT logo_png FROM school_card_profiles WHERE institution_id=$1',[a.institution_id]);const logo=png??old?.logo_png;if(!logo)return false;
 await c.query('INSERT INTO school_card_profiles(institution_id,logo_png,institute,ministry,direction,division,address,city_zone,country,email,website,updated_by) VALUES($1,$2,$3,$4,$5,$6,$7,$8,$9,$10,$11,$12) ON CONFLICT(institution_id) DO UPDATE SET logo_png=excluded.logo_png,institute=excluded.institute,ministry=excluded.ministry,direction=excluded.direction,division=excluded.division,address=excluded.address,city_zone=excluded.city_zone,country=excluded.country,email=excluded.email,website=excluded.website,updated_at=now(),updated_by=excluded.updated_by',[a.institution_id,logo,...values,a.id]);await c.query("INSERT INTO audit_events(institution_id,actor_id,action,subject_id) VALUES($1,$2,'card-profile-update',$3)",[a.institution_id,a.id,a.institution_id]);return true;});
 if(!ok)return reply('Ajoutez le logo officiel de votre établissement.',400);
 return Response.json({ok:true},{headers:{'Cache-Control':'no-store'}});
 }catch(e){console.error('card profile update failed',e instanceof Error?e.name:'unknown',typeof e==='object'&&e!==null&&'code' in e?String(e.code):'');return reply('Impossible d’enregistrer le profil. Vérifiez le logo et les champs.',422);}
}
