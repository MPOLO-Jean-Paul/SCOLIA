import {releaseId} from '../../../lib/release';
export const dynamic='force-dynamic';
export function GET(){return Response.json({release:releaseId},{headers:{'Cache-Control':'private, no-store'}});}
