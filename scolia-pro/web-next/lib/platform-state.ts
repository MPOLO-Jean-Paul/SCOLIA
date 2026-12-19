import {db} from './db';
// Cette branche publie l’API native sur la plateforme scolaire déjà active.
// La suspension des établissements s’applique aussi sur un déploiement de test.
export const platformEnabled=()=>true;
export async function platformReady(){
 if(!platformEnabled())return true;
 const {rows:[r]}=await db().query('SELECT initialized_at IS NOT NULL AS ready FROM platform_state WHERE singleton');
 return r?.ready===true;
}
