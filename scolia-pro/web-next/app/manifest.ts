import type {MetadataRoute} from 'next';
export default function manifest():MetadataRoute.Manifest{return {name:'SCOLIA Pro Web',short_name:'SCOLIA',start_url:'/',scope:'/',display:'standalone',background_color:'#f8fafd',theme_color:'#0b57d0',icons:[{src:'/scolia.png',sizes:'any',type:'image/png'},{src:'/scolia.svg',sizes:'any',type:'image/svg+xml'}]};}
