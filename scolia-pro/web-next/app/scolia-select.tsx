'use client';
import {Children,isValidElement,useEffect,useId,useRef,useState,type ReactNode,type KeyboardEvent} from 'react';
import {Check,ChevronRight,Search,X} from './access-icons';
import './scolia-select.css';
type Option={value:string;label:string;disabled:boolean};
type Props={name?:string;value?:string;defaultValue?:string;required?:boolean;disabled?:boolean;children:ReactNode;'aria-label'?:string;onValueChange?:(value:string)=>void};
function textOf(node:ReactNode):string{return Children.toArray(node).map(n=>typeof n==='string'||typeof n==='number'?String(n):isValidElement<{children?:ReactNode}>(n)?textOf(n.props.children):'').join('');}
function parse(node:ReactNode):Option[]{return Children.toArray(node).flatMap(n=>{if(!isValidElement<{value?:string|number;disabled?:boolean;children?:ReactNode}>(n))return [];if(n.type!=='option')return parse(n.props.children);const label=textOf(n.props.children);return [{value:String(n.props.value??label),label,disabled:!!n.props.disabled}];});}
const norm=(s:string)=>s.toLocaleLowerCase('fr').normalize('NFD').replace(/[\u0300-\u036f]/g,'');
export function ScoliaSelect({name,value,defaultValue,required=false,disabled=false,children,onValueChange,'aria-label':ariaLabel}:Props){
 const options=parse(children),id=useId(),trigger=useRef<HTMLButtonElement>(null),native=useRef<HTMLSelectElement>(null),dialog=useRef<HTMLDialogElement>(null),search=useRef<HTMLInputElement>(null),[local,setLocal]=useState(defaultValue??options.find(o=>!o.disabled)?.value??''),[open,setOpen]=useState(false),[query,setQuery]=useState('');
 const controlled=value!==undefined,selected=controlled?value:local,current=options.find(o=>o.value===selected);
 const visible=options.filter(o=>norm(o.label).includes(norm(query.trim())));
 useEffect(()=>{if(!controlled)setLocal(defaultValue??options.find(o=>!o.disabled)?.value??'');},[defaultValue,controlled]);
 useEffect(()=>{const form=native.current?.form;if(!form)return;const reset=()=>{if(!controlled)setLocal(defaultValue??options.find(o=>!o.disabled)?.value??'');};form.addEventListener('reset',reset);return()=>form.removeEventListener('reset',reset);},[defaultValue,controlled]);
 function show(){if(disabled||!dialog.current||dialog.current.open)return;setQuery('');dialog.current.showModal();setOpen(true);requestAnimationFrame(()=>{if(options.length>8)search.current?.focus();else(dialog.current?.querySelector<HTMLButtonElement>('[aria-checked="true"]:not(:disabled)')??dialog.current?.querySelector<HTMLButtonElement>('[role="radio"]:not(:disabled)'))?.focus();});}
 function hide(){dialog.current?.close();setOpen(false);setQuery('');trigger.current?.focus();}
 function choose(o:Option){if(o.disabled)return;if(!controlled)setLocal(o.value);onValueChange?.(o.value);hide();}
 function keys(e:KeyboardEvent<HTMLDivElement>){if(!['ArrowDown','ArrowUp','Home','End'].includes(e.key))return;const items=Array.from(e.currentTarget.querySelectorAll<HTMLButtonElement>('[role="radio"]:not(:disabled)'));if(!items.length)return;e.preventDefault();const i=items.indexOf(document.activeElement as HTMLButtonElement);const next=e.key==='Home'?0:e.key==='End'?items.length-1:e.key==='ArrowDown'?Math.min(i+1,items.length-1):Math.max(i-1,0);items[next]?.focus();}
 return <span className="scolia-select">
 <button ref={trigger} type="button" className="scolia-select-trigger" aria-label={ariaLabel?ariaLabel+': '+(current?.label??'Choisir'):undefined} aria-haspopup="dialog" aria-expanded={open} aria-controls={id} disabled={disabled||!options.length} onClick={show}><span>{current?.label??'Choisir'}</span><ChevronRight size={17} aria-hidden="true"/></button>
 {/* Native control is only a form-value/constraint bridge; it never receives pointer or keyboard interaction. */}
 <select ref={native} className="scolia-select-bridge" aria-hidden="true" tabIndex={-1} name={name} required={required} disabled={disabled} value={selected} onChange={()=>{}} onInvalid={e=>{e.preventDefault();trigger.current?.focus();show();}}>{children}</select>
 <dialog ref={dialog} id={id} className="scolia-picker" aria-labelledby={id+'-title'} onCancel={e=>{e.preventDefault();hide();}} onClose={()=>{setOpen(false);setQuery('');}} onClick={e=>{if(e.target===e.currentTarget){const r=e.currentTarget.getBoundingClientRect();if(e.clientX<r.left||e.clientX>r.right||e.clientY<r.top||e.clientY>r.bottom)hide();}}}>
 <div className="scolia-picker-header"><h2 id={id+'-title'}>{ariaLabel??'Choisir une option'}</h2><button type="button" aria-label="Fermer la sélection" onClick={hide}><X size={22}/></button></div>
 {options.length>8&&<div className="scolia-picker-search"><Search size={19}/><input ref={search} aria-label="Rechercher une option" placeholder="Rechercher…" value={query} onChange={e=>setQuery(e.target.value)}/></div>}
 <div className="scolia-picker-options" role="radiogroup" aria-labelledby={id+'-title'} onKeyDown={keys}>{visible.map((o,i)=><button key={o.value+'-'+i} type="button" role="radio" aria-checked={o.value===selected} disabled={o.disabled} onClick={()=>choose(o)}><span>{o.label}</span><span className="scolia-picker-check" aria-hidden="true">{o.value===selected&&<Check size={18}/>}</span></button>)}{!visible.length&&<p>Aucune option trouvée.</p>}</div>
 <div className="scolia-picker-footer"><button type="button" onClick={hide}>Annuler</button></div></dialog></span>;
}
