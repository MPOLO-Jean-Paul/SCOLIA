import type { NextConfig } from 'next';
const config: NextConfig = { poweredByHeader:false, async headers(){return [{source:'/((?!_next/static|_next/image).*)',headers:[{key:'Cache-Control',value:'private, no-store'},{key:'X-Content-Type-Options',value:'nosniff'},{key:'Referrer-Policy',value:'no-referrer'},{key:'X-Frame-Options',value:'DENY'},{key:'Permissions-Policy',value:'camera=(self), microphone=(), geolocation=(self)'}]}] } };
export default config;
