import {db} from './db';
export const platformEnabled=()=>process.env.SCOLIA_PLATFORM_V3==='1';
export async function platformReady(){
 if(!platformEnabled())return true;
 const {rows:[r]}=await db().query('SELECT initialized_at IS NOT NULL AS ready FROM platform_state WHERE singleton');
 return r?.ready===true;
}
