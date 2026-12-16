// A certificate is public; the signing key must never reach this server.
export const dynamic='force-dynamic';
export function GET(){
 const fingerprints=[...new Set((process.env.SCOLIA_TWA_CERT_SHA256??'').split(',').map(v=>v.trim().toUpperCase()).filter(v=>/^([0-9A-F]{2}:){31}[0-9A-F]{2}$/.test(v)))];
 const statements=fingerprints.length?[{relation:['delegate_permission/common.handle_all_urls'],target:{namespace:'android_app',package_name:'org.jpservices.scolia.web',sha256_cert_fingerprints:fingerprints}}]:[];
 return Response.json(statements,{headers:{'Cache-Control':'no-store'}});
}
