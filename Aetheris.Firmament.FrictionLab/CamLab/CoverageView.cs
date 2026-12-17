namespace Aetheris.Firmament.FrictionLab.CamLab;

internal static class CoverageView
{
    internal const string Style = """
#coverage{margin-bottom:18px;padding:18px 20px;font-size:13px}
#coverage h2{margin-bottom:4px}
#coverage .counts{font-weight:600;padding:6px 10px;background:#fff1d9;color:#854112;border-radius:5px}
#coverage .complete{background:#dff4ed;color:#136957}
#coverage .sequence{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(195px,100%),1fr));gap:12px;margin-top:16px}
#coverage .lane{background:#f1f5f5;padding:10px;border-radius:7px;min-width:0}
#coverage small{display:block;margin:0 0 8px}
#coverage .op{width:100%;display:flex;align-items:center;gap:8px;justify-content:space-between;text-align:left;padding:8px;margin-top:4px;background:white;border:1px solid #d6ddda;overflow-wrap:anywhere}
#coverage .op:hover,#coverage .op[aria-pressed=true]{color:white;background:#183849;border-color:#183849}
#coverage .op span{white-space:nowrap;flex:none;font-size:11px;padding:2px 6px;border-radius:4px}
#coverage .Missing{background:#ffeddf;color:#903609}
#coverage .Blocked{background:#ffe9b9;color:#684500}
#coverage .Planned{background:#dff4ed;color:#136957}
#coverage .detail{margin:14px 0;padding:12px 14px;border-left:3px solid #208379;background:#f5f9f8}
#coverage .detail button{margin:6px 6px 0 0}
#coverage summary{cursor:pointer;font-weight:600}
#coverage details p{margin-top:6px}
#coverage .inspectionRow{display:grid;grid-template-columns:2fr 1fr;gap:12px;padding:10px 0;border-top:1px solid #d6ddda;overflow-wrap:anywhere}
#coverage .inspectionRow small{margin:4px 0 0;text-transform:none;letter-spacing:normal}
#coverage .inspectionRow strong{color:#923d10}
""";

    internal const string Script = """
function showCoverage(s){
  const root=$('coverage'),review=data.coverage?.find(c=>c.setup===s.name);
  root.hidden=!review;
  if(!review)return;
  root.replaceChildren();
  const head=add(root,'div');head.className='row';
  add(head,'h2','Operation dependencies');
  add(head,'div',(review.complete?'Complete':'Incomplete')+' · '+review.planned+' planned · '+review.blocked+' blocked · '+review.missing+' missing').className='counts'+(review.complete?' complete':'');
  const ops=review.operations, byId=new Map(ops.map(o=>[o.id,o]));
  const names={Island:'Clear around',Profile:'Profile',Shaft:'Hole',Seat:'Counterbore'};
  const title=o=>o.kind==='Facing'?'Face '+o.id.split('/')[1]:(o.kind==='Seat'&&s.holes.some(h=>h.name===o.feature&&h.sinkAngle!=null)?'Countersink':names[o.kind]??o.kind)+' · '+(o.feature??o.id);
  const n=ops.filter(o=>o.pathIndex!=null).length;
  add(root,'p',n+' of '+ops.length+' operations have paths. '+fmt(review.pathVolume)+' of '+fmt(review.requiredVolume)+' mm³ represented. Groups show prerequisites. Cutting order still needs review.');
  const seq=add(root,'div');seq.className='sequence';
  const detail=add(root,'div');detail.className='detail';detail.setAttribute('aria-live','polite');
  const buttons=new Map(), lanes=new Map();
  function inspect(o){
    for(const [id,b] of buttons)b.setAttribute('aria-pressed',o.id===id);
    detail.replaceChildren();
    const z=o.entryZ==null?'':' · Z '+fmt(o.entryZ)+' → '+fmt(o.endZ)+' mm';
    add(detail,'b',title(o)+z+(o.volume!=null?' · '+fmt(o.volume)+' mm³':'')+(o.pathIndex!=null?' · Path available':''));
    add(detail,'p',o.reason+' '+o.remedy);
    for(const d of o.requires){
      const parent=byId.get(d.id);
      if(parent)add(detail,'button','Requires '+title(parent)+' · '+d.reason).onclick=()=>inspect(parent);
    }
    for(const child of ops.filter(v=>v.requires.some(d=>d.id===o.id)))
      add(detail,'button','Then '+title(child)+' →').onclick=()=>inspect(child);
    select(report.features.find(f=>f.name===o.feature)??null,o);
  }
  for(const o of ops){
    if(!lanes.has(o.orderGroup)){
      const lane=add(seq,'div');lane.className='lane';lanes.set(o.orderGroup,lane);
      add(lane,'small','Group '+o.orderGroup);
    }
    const button=add(lanes.get(o.orderGroup),'button',title(o));button.className='op';
    add(button,'span',o.status).className=o.status;
    button.onclick=()=>inspect(o);buttons.set(o.id,button);
  }
  if(ops.length){
    inspect(ops.find(o=>o.status!=='Planned')??ops[0]);
    select(null);
  }else detail.hidden=true;
  const plan=data.inspectionPlan;
  if(plan?.items.length){
    const list=add(root,'details');
    add(list,'summary','Inspection and shop notes · '+plan.assigned+'/'+plan.items.length+' assigned · '+plan.limitReviews+' limits to review');
    add(list,'p','Planning only. Confirm capability, sampling and acceptance limits with the shop. All lengths in mm.');
    for(const t of report.toleranceStackups??[]){
      const line=add(list,'p');
      add(line,'b',t.name+' · '+t.worstCaseMinimum+' to '+t.worstCaseMaximum+' mm');
      add(line,'small','Required minimum '+t.requiredMinimum+' mm · '+t.contributions.map(c=>
        (c.sign<0?'− ':'+ ')+c.relationStableId+' ('+c.provenance+')').join(' '));
    }
    const groups=new Map();
    for(const q of plan.items){
      const group=q.bundle??(q.note?'Shop notes':'Other requirements');
      if(!groups.has(group)){
        const section=add(list,'details');
        add(section,'summary',group);
        groups.set(group,section);
      }
      const section=groups.get(group), a=q.assignment;
      if(q.unresolved||!a)section.open=true;
      const entry=add(section,'div');entry.className='inspectionRow';
      const req=add(entry,'div');
      add(req,'b',q.name+' · '+(q.quantity>1?q.quantity+'× ':'')+q.kind);
      const tol=q.needsLimitReview?' · review limits':q.basic?' · basic':
        q.plus==null&&q.minus==null?'':' +'+(q.plus??0)+' / −'+Math.abs(q.minus??0);
      if(q.nominal!=null)add(req,'p',q.nominal+tol);
      const r=q.requirement;
      if(r?.source==='General')add(req,'small',r.provenance+(r.edition==null?'':r.editionPinned?' · pinned':' · rolling')+' · '+r.minimum+' to '+r.maximum+' mm');
      if(q.control?.source==='General')add(req,'small',q.control.provenance+' · nominal geometry checked');
      if(q.zoneTolerance!=null)add(req,'p',[(q.zoneForm==='Cylindrical'?'Ø':'')+q.zoneTolerance,
        ...q.modifiers,...q.datumReferences].join(' | '));
      if(q.note)add(req,'p',q.note);
      else add(req,'small',(q.origin?'From '+q.origin+' to ':'')+q.targets.join(', ')+' · faces '+q.faces.join(', '));
      for(const p of q.basicAxes)add(req,'p',(p.target??'Axis')+' · basic · Ø'+p.diameter+' · X from '+p.xDatum+' = '+p.x+' · Y from '+p.yDatum+' = '+p.y);
      if(q.unresolved)add(req,'strong',q.unresolved);
      const how=add(entry,'div');
      add(how,'b',a?a.method:'Unassigned · consider '+q.suggestedMethod);
      if(a)add(how,'small',(a.frequency==='FirstArticle'?'First article':'Every part')+' · '+a.step);
    }
    return;
  }
  const pmi=report.inspection;
  if(pmi&&Object.values(pmi).some(items=>items.length)){
    const list=add(root,'details');
    add(list,'summary','Inspection and shop notes · unverified');
    const qty=q=>q.quantity>1?q.quantity+'× ':'';
    for(const q of pmi.datums)add(list,'p','Datum '+q.label+' · '+q.target);
    for(const q of [...pmi.holes,...pmi.dimensions]){
      const tol=q.tolerancePlus==null&&q.toleranceMinus==null?'':'  +'+(q.tolerancePlus??0)+' / −'+Math.abs(q.toleranceMinus??0);
      add(list,'p',(q.name??q.featureId)+' · '+qty(q)+(q.diameter!=null?'Ø':'')+(q.diameter??q.value)+' mm'+tol);
    }
    for(const q of pmi.controls)add(list,'p',q.name+' · '+qty(q)+q.toleranceKind+' '+(q.zoneForm==='Cylindrical'?'Ø':'')+q.value+' mm '+q.modifiers.join(' ')+' '+q.datumReferences.join(' / '));
    for(const q of pmi.notes)add(list,'p',q.text);
  }
}
""";
}
