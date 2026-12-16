'use client';
import Link,{useLinkStatus} from 'next/link';
import {InstallControl} from './register-worker';
import {NativeMoon,NativeSun,NativeMonitor} from './access-icons';
import {UpdateNotice} from './release-control';
import {usePathname,useRouter} from 'next/navigation';
import {useEffect,useRef,useState,useTransition,type ReactNode,type KeyboardEvent} from 'react';
import {LayoutDashboard,Users,UserPlus,GraduationCap,Wallet,HandCoins,Receipt,CalendarCheck,ClipboardList,UserRound,Settings,ShieldCheck,FileCheck,FileSpreadsheet,Search,Menu,X,ChevronDown,ChevronUp,RefreshCw,Sun,Moon,Monitor,Wifi,WifiOff,LogOut,BookOpen,ChevronRight,type NativeIcon,ExamCard,Collection,CashRegister,Payroll,Payslip,Attendance,StaffClock,Deliberation,AcademicDebt,DocumentVerify,AppPermissions,UserManagement,StaffGroup,AdminGroup,FinanceGroup} from './access-icons';
type User={name:string;role:string;institution:string;kind:string};
type Command={label:string;href:string;icon:NativeIcon};
type Group={id:string;label:string;commands:Command[]};
const groupHint:Record<string,string>={accueil:'Indicateurs et actions rapides',apprenants:'Inscriptions, dossiers, vie scolaire',finance:'Versements, suivi et caisse',pedagogie:'Cours, notes et résultats',personnel:'Pointage et salaires',administration:'Comptes, réglages et sécurité'};
const roles:Record<string,string>={admin:'Administrateur',secretary:'Secrétariat',accountant:'Comptabilité',teacher:'Enseignant',promoter:'Promoteur',staff:'Personnel'};
const cmd=(label:string,href:string,icon:NativeIcon):Command=>({label,href,icon});
const groupIcons:Record<string,NativeIcon>={accueil:LayoutDashboard,apprenants:Users,finance:FinanceGroup,pedagogie:BookOpen,personnel:StaffGroup,administration:AdminGroup};
function groups(user:User):Group[]{
 const r=user.role,manage=['admin','secretary'].includes(r),finance=['admin','secretary','accountant'].includes(r),teach=manage||r==='teacher'&&['ITM','IEM'].includes(user.kind);
 const items:Group[]=[{id:'accueil',label:'Accueil',commands:[cmd('Tableau de bord','/',LayoutDashboard)]}];
 if(manage)items.push({id:'apprenants',label:'Apprenants',commands:[cmd('Dossiers et inscriptions','/apprenants',Users),cmd('Inscrire','/apprenants?new=1#nouvelle-inscription',UserPlus),cmd('Présences et discipline','/vie-scolaire',Attendance),cmd('Cartes d’examens','/examens',ExamCard)]});
 if(finance)items.push({id:'finance',label:'Finances',commands:[cmd('Encaissements','/finance',HandCoins),cmd('Recouvrement','/finance/suivi',Collection),cmd('Caisse et dépenses','/finance/caisse',CashRegister)]});
 if(teach)items.push({id:'pedagogie',label:'Pédagogie',commands:[cmd(r==='teacher'?'Mes cours':'Cours et évaluations','/pedagogie',BookOpen),...(manage&&['ITM','IEM'].includes(user.kind)?[cmd('Délibérations','/pedagogie/resultats',Deliberation)]:[]),...(manage&&user.kind==='ESU'?[cmd('Dettes académiques','/pedagogie/lmd/dettes',AcademicDebt)]:[])]});
 items.push({id:'personnel',label:'Personnel',commands:[cmd(manage?'Personnel et pointage':'Mon pointage','/personnel',StaffClock),cmd(['admin','accountant'].includes(r)?'Gestion de la paie':'Mes bulletins','/personnel/paie',['admin','accountant'].includes(r)?Payroll:Payslip)]});
 const admin:Command[]=[];if(manage)admin.push(cmd('Paramètres de l’établissement','/parametres',Settings));if(r==='admin')admin.push(cmd('Utilisateurs','/utilisateurs',UserManagement));if(['admin','secretary','accountant','teacher'].includes(r))admin.push(cmd('Vérifier un document','/verification',DocumentVerify));
 admin.push(cmd('Autorisations de l’application','/autorisations',AppPermissions));
 if(admin.length)items.push({id:'administration',label:'Administration',commands:admin});
 return items;
}
type Theme='system'|'light'|'dark';
const themes:Theme[]=['system','light','dark'];
const themeLabels={system:'Système',light:'Clair',dark:'Sombre'};
export function ThemeControl({native=false}:{native?:boolean}={}){
 const [theme,setTheme]=useState<Theme>('system');
 useEffect(()=>{const sync=()=>{try{const saved=localStorage.getItem('scolia.web.theme') as Theme;const v=themes.includes(saved)?saved:'system';setTheme(v);document.documentElement.dataset.theme=v;}catch{}};sync();window.addEventListener('storage',sync);return()=>window.removeEventListener('storage',sync);},[]);
 function cycle(){const next=themes[(themes.indexOf(theme)+1)%themes.length];setTheme(next);document.documentElement.dataset.theme=next;try{localStorage.setItem('scolia.web.theme',next);}catch{}}
 const Icon=native?(theme==='dark'?NativeMoon:theme==='light'?NativeSun:NativeMonitor):(theme==='dark'?Moon:theme==='light'?Sun:Monitor);
 return <button type="button" className="shell-icon" onClick={cycle} aria-label={'Thème : '+themeLabels[theme]+'. Changer le thème'} title={'Thème : '+themeLabels[theme]}><Icon size={19} aria-hidden="true"/></button>;
}
function NavigationPending(){
 const {pending}=useLinkStatus();
 return <span className="navigation-pending" role="status" aria-live="polite">{pending?'Chargement…':''}</span>;
}
function NetworkStatus(){
 const [online,setOnline]=useState(true);
 useEffect(()=>{const update=()=>setOnline(navigator.onLine);update();window.addEventListener('online',update);window.addEventListener('offline',update);return()=>{window.removeEventListener('online',update);window.removeEventListener('offline',update);};},[]);
 const Icon=online?Wifi:WifiOff;
 return <span className="network-status" role="status"><Icon size={15} aria-hidden="true"/>{online?'Réseau disponible':'Hors connexion'}</span>;
}
function activeCommand(items:Group[],path:string,hash:string){
 const commands=items.flatMap(g=>g.commands.map(c=>({group:g.id,href:c.href})));
 const anchored=hash&&commands.find(c=>c.href.includes('#')&&c.href.split(/[?#]/)[0]===path&&'#'+c.href.split('#')[1]===hash);
 if(anchored)return anchored;
 return commands.filter(c=>!c.href.includes('?')&&!c.href.includes('#')&&(path===c.href||(c.href!=='/'&&path.startsWith(c.href+'/')))).sort((a,b)=>b.href.length-a.href.length)[0];
}
function targetGroup(items:Group[],path:string,hash:string){return activeCommand(items,path,hash)?.group??'accueil';}
export function AppShell({user,children}:{user:User|null;children:ReactNode}){
 const path=usePathname(),router=useRouter(),items=user?groups(user):[];
 const [refreshing,startRefresh]=useTransition();
 const [expanded,setExpanded]=useState<Record<string,boolean>>({});
 const [sidebar,setSidebar]=useState(true),[keyboard,setKeyboard]=useState(false),[menuOpen,setMenuOpen]=useState(false);
 const [hash,setHash]=useState(''),[tab,setTab]=useState<string|null>(null),[collapsed,setCollapsed]=useState(false),[query,setQuery]=useState(''),[logoutBusy,setLogoutBusy]=useState(false),[logoutError,setLogoutError]=useState('');
 const lastMenuTrigger=useRef<HTMLButtonElement|null>(null);
 const drawer=useRef<HTMLDialogElement>(null),search=useRef<HTMLDialogElement>(null),menuTrigger=useRef<HTMLButtonElement>(null),searchTrigger=useRef<HTMLButtonElement>(null);
 const active=items.find(g=>g.id===tab)??items.find(g=>g.id===targetGroup(items,path,hash))??items[0];
 const selectedCommand=activeCommand(items,path,hash);
 const mobileGroup=items.find(g=>g.id===targetGroup(items,path,hash));
 const isExpanded=(g:Group)=>expanded[g.id]??(g.id===mobileGroup?.id);
 function toggleGroup(g:Group){setExpanded(old=>({...old,[g.id]:!isExpanded(g)}));}
 const phoneCommands=items.filter(g=>['accueil','apprenants','finance','pedagogie','personnel'].includes(g.id)).slice(0,4).map(g=>({...g.commands[0],icon:groupIcons[g.id]??g.commands[0].icon,label:g.id==='accueil'?'Accueil':g.id==='apprenants'?'Apprenants':g.id==='finance'?'Finances':g.id==='pedagogie'?'Cours':'Personnel',group:g.id}));
 useEffect(()=>{const vv=window.visualViewport;let max=window.innerHeight;const update=()=>{const focused=document.activeElement?.matches('input:not([type=checkbox]):not([type=radio]),textarea,[contenteditable=true]');if(!focused)max=window.innerHeight;setKeyboard(!!focused&&max-(vv?.height??window.innerHeight)>140);};vv?.addEventListener('resize',update);window.addEventListener('resize',update);document.addEventListener('focusin',update);document.addEventListener('focusout',update);return()=>{vv?.removeEventListener('resize',update);window.removeEventListener('resize',update);document.removeEventListener('focusin',update);document.removeEventListener('focusout',update);};},[]);
 useEffect(()=>{const update=()=>{setHash(window.location.hash);setTab(null);};update();window.addEventListener('hashchange',update);window.addEventListener('popstate',update);return()=>{window.removeEventListener('hashchange',update);window.removeEventListener('popstate',update);};},[path]);
 useEffect(()=>{setExpanded({});drawer.current?.close();search.current?.close();setQuery('');if(!window.location.hash)document.getElementById('scolia-content')?.scrollTo({top:0,behavior:'instant'});},[path]);
 useEffect(()=>{const keyboard=(e:globalThis.KeyboardEvent)=>{if(user&&(e.ctrlKey||e.metaKey)&&e.key.toLowerCase()==='k'){e.preventDefault();if(!search.current?.open)search.current?.showModal();}if(user&&e.ctrlKey&&e.key==='F1'){e.preventDefault();setCollapsed(c=>!c);}};window.addEventListener('keydown',keyboard);return()=>window.removeEventListener('keydown',keyboard);},[user]);
 function openMenu(trigger:HTMLButtonElement){
  const panel=drawer.current;if(!panel||panel.open)return;
  lastMenuTrigger.current=trigger;panel.showModal();
  panel.querySelector<HTMLButtonElement>('[data-drawer-close]')?.focus({preventScroll:true});
  panel.scrollTop=0;panel.querySelector('.drawer-body')?.scrollTo({top:0,behavior:'instant'});
  setMenuOpen(true);
 }
 function navigate(href?:string){drawer.current?.close();search.current?.close();setQuery('');setTab(null);if(href&&href.split(/[?#]/)[0]===path)setHash(href.includes('#')?'#'+href.split('#')[1]:'');}
 function ribbonKey(e:KeyboardEvent<HTMLDivElement>){const at=items.findIndex(g=>g.id===active?.id);const next=e.key==='ArrowRight'?(at+1)%items.length:e.key==='ArrowLeft'?(at-1+items.length)%items.length:e.key==='Home'?0:e.key==='End'?items.length-1:-1;if(next<0)return;e.preventDefault();setTab(items[next].id);document.getElementById('shell-tab-'+items[next].id)?.focus();}
 async function logout(){setLogoutBusy(true);setLogoutError('');try{const r=await fetch('/api/logout',{method:'POST',headers:{'Content-Type':'application/json'},body:'{}'});if(!r.ok)throw Error();navigate();router.replace('/');router.refresh();}catch{setLogoutError('Déconnexion impossible. Réessayez.');}finally{setLogoutBusy(false);}}
 if(!user||path==='/activation'||path==='/plateforme')return <><div className="auth-theme"><InstallControl native/><ThemeControl native/></div>{children}</>;
 if(path.startsWith('/personnel/paie/bulletin/'))return <>{children}</>;
 const flat=items.flatMap(g=>g.commands.map(c=>({...c,group:g.label}))),normalized=query.trim().toLocaleLowerCase('fr').normalize('NFD').replace(/[\u0300-\u036f]/g,'');
 const matches=flat.filter(c=>(c.label+' '+c.group).toLocaleLowerCase('fr').normalize('NFD').replace(/[\u0300-\u036f]/g,'').includes(normalized));
 const current=(href:string)=>href===selectedCommand?.href;
 const command=(c:Command,mobile=false)=><Link key={c.href} href={c.href} onClick={()=>navigate(c.href)} prefetch={false} className={mobile?'drawer-command':'ribbon-command'} aria-current={current(c.href)?'page':undefined}><c.icon size={mobile?22:28} aria-hidden="true"/><span>{c.label}</span><NavigationPending/>{mobile&&<ChevronRight className="nav-trailing" size={17} aria-hidden="true"/>}</Link>;
 const groupButton=(g:Group,where:string)=>{const Icon=groupIcons[g.id]??g.commands[0].icon;return <button type="button" className="nav-group-toggle" aria-label={g.label} aria-expanded={isExpanded(g)} aria-controls={where+'-group-'+g.id} onClick={()=>toggleGroup(g)}><Icon size={20} aria-hidden="true"/><span><strong>{g.label}</strong><small>{groupHint[g.id]}</small></span>{isExpanded(g)?<ChevronUp size={18}/>:<ChevronDown size={18}/>}</button>;};
 return <div className="app-shell" data-keyboard={keyboard?"yes":"no"}><a href="#scolia-content" className="skip-link">Aller au contenu</a>
 <header className="app-chrome"><div className="app-titlebar"><button type="button" ref={menuTrigger} className="shell-icon mobile-menu-trigger" aria-label="Ouvrir le menu" onClick={e=>openMenu(e.currentTarget)}><Menu size={24}/></button><button type="button" className="shell-icon desktop-refresh" aria-expanded={sidebar} aria-label={sidebar?"Masquer le volet":"Afficher le volet"} onClick={()=>setSidebar(v=>!v)}><Menu size={19}/></button><Link href="/" className="shell-brand" aria-label="SCOLIA Pro, accueil"><img src="/scolia.svg" alt="" width="30" height="30"/><strong>SCOLIA Pro</strong></Link><span className="mobile-page-title">{mobileGroup?.label??"SCOLIA Pro"}</span><span className="shell-institution" title={user.institution}>{user.institution}</span><div className="shell-tools"><div className="desktop-install"><InstallControl/></div><button ref={searchTrigger} className="shell-search" type="button" aria-label="Rechercher une commande" title="Rechercher (Ctrl+K)" onClick={()=>search.current?.showModal()}><Search size={18}/><span>Rechercher une commande</span><kbd>Ctrl K</kbd></button><button className="shell-icon desktop-refresh" type="button" aria-label={refreshing?'Actualisation en cours':'Actualiser'} disabled={refreshing} aria-busy={refreshing} onClick={()=>startRefresh(()=>router.refresh())}><RefreshCw size={18} aria-hidden="true"/></button><ThemeControl/><button type="button" className="shell-icon desktop-logout" aria-label="Se déconnecter" disabled={logoutBusy} onClick={logout}><LogOut size={19}/></button></div></div>
 <div className="desktop-ribbon"><div className="ribbon-tabs"><div role="tablist" aria-label="Ruban SCOLIA" onKeyDown={ribbonKey}>{items.map(g=><button key={g.id} type="button" role="tab" id={'shell-tab-'+g.id} aria-selected={g.id===active?.id} aria-controls="shell-ribbon-panel" tabIndex={g.id===active?.id?0:-1} onClick={()=>{setTab(g.id);setCollapsed(false);}}>{g.label}</button>)}</div><button type="button" className="shell-icon" aria-expanded={!collapsed} aria-label={collapsed?'Afficher le ruban':'Réduire le ruban'} onClick={()=>setCollapsed(c=>!c)}>{collapsed?<ChevronDown size={18}/>:<ChevronUp size={18}/>}</button></div>
 {!collapsed&&active&&<div className="ribbon-panel" role="tabpanel" id="shell-ribbon-panel" aria-labelledby={'shell-tab-'+active.id}>{active.commands.map(c=>command(c))}<span className="ribbon-group-label">{active.label}</span></div>}</div>
 {logoutError&&<p className="shell-error" role="alert">{logoutError}</p>}</header>
 <div className="desktop-body">{sidebar&&<aside className="desktop-sidebar" aria-label="Volet de navigation">{items.map(g=><section key={g.id} className="nav-group">{groupButton(g,"desktop")}<div id={"desktop-group-"+g.id} hidden={!isExpanded(g)}>{g.commands.map(c=><Link key={c.href} href={c.href} prefetch={false} onClick={()=>navigate(c.href)} aria-current={current(c.href)?'page':undefined}><c.icon aria-hidden="true"/><span>{c.label}</span><NavigationPending/></Link>)}</div></section>)}</aside>}<div id="scolia-content" className="shell-content" tabIndex={-1}>{children}</div></div>
 <footer className="shell-status"><span>{user.name} · {roles[user.role]??user.role}</span><NetworkStatus/><UpdateNotice/><span>SCOLIA Pro Web</span></footer>
 <div className="phone-tabs" role="navigation" aria-label="Onglets mobiles">{phoneCommands.map(c=><Link key={c.href} href={c.href} prefetch={false} onClick={()=>navigate(c.href)} aria-current={mobileGroup?.id===c.group?"page":undefined}><span className="tabicon"><c.icon size={21} aria-hidden="true"/></span><span>{c.label}</span><NavigationPending/></Link>)}<button type="button" aria-label="Menu mobile" aria-expanded={menuOpen} onClick={e=>openMenu(e.currentTarget)}><span className="tabicon"><Menu size={21}/></span><span>Menu</span></button></div><dialog ref={drawer} className="mobile-drawer" aria-label="Navigation principale" onClose={()=>{setMenuOpen(false);(lastMenuTrigger.current??menuTrigger.current)?.focus();}}><div className="dialog-heading"><img src="/scolia.svg" alt="" width="34" height="34"/><div><strong>SCOLIA Pro</strong><small>{user.institution}</small></div><button className="shell-icon" type="button" aria-label="Fermer le menu" data-drawer-close onClick={()=>drawer.current?.close()}><X size={24}/></button></div><div className="drawer-user">{user.name}<small>{roles[user.role]??user.role}</small></div><div className="drawer-body" role="navigation" aria-label="Modules SCOLIA">{items.map(g=><section key={g.id} className="nav-group">{groupButton(g,"mobile")}<div id={"mobile-group-"+g.id} hidden={!isExpanded(g)}>{g.commands.map(c=>command(c,true))}</div></section>)}</div><div className="drawer-footer"><div className="drawer-install"><InstallControl/><span>Installation de l’application</span></div><button type="button" disabled={logoutBusy} onClick={logout}><LogOut size={18}/> Se déconnecter</button>{logoutError&&<p role="alert">{logoutError}</p>}</div></dialog>
 <dialog ref={search} className="command-dialog" aria-label="Recherche de commandes" onClose={()=>{setQuery('');searchTrigger.current?.focus();}}><div className="dialog-heading"><strong>Rechercher une commande</strong><button className="shell-icon" type="button" aria-label="Fermer la recherche" onClick={()=>search.current?.close()}><X size={22}/></button></div><label className="command-search"><Search size={20} aria-hidden="true"/><input aria-label="Filtrer les commandes" placeholder="Ex. encaissements, examens…" value={query} onChange={e=>setQuery(e.target.value)} autoFocus/></label><div className="command-results">{matches.map(c=><Link key={c.href} href={c.href} onClick={()=>navigate(c.href)} prefetch={false}><c.icon size={20} aria-hidden="true"/><span>{c.label}<small>{c.group}</small></span><NavigationPending/></Link>)}{!matches.length&&<p>Aucune commande disponible.</p>}</div><p className="command-hint">Échap pour fermer · Recherche limitée aux commandes autorisées.</p></dialog>
 </div>;
}
