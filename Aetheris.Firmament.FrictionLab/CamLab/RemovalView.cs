using System.Text.Json;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.Firmament.FrictionLab.CamLab;

public static class RemovalView
{
    public static string Render(CncJob job) => Render(JsonSerializer.Serialize(job, JsonSerializerOptions.Web));
    internal static string Render(string json) => """
<!doctype html>
<html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Aetheris · Milling review</title>
<style>
*{box-sizing:border-box}
body{background:#f5f6f3;color:#182c36;font:15px system-ui,sans-serif;margin:0;font-variant-numeric:tabular-nums}
main{max-width:1540px;margin:auto;padding:30px 3.5%}
header,.row,.legend,.stats{display:flex;align-items:center;justify-content:space-between;gap:12px;flex-wrap:wrap}
small,.eyebrow{font:600 11px ui-monospace,Consolas,monospace;letter-spacing:1.4px;color:#51707b;text-transform:uppercase}
h1,h2,p{margin:0}h1{font-size:34px;letter-spacing:-1.4px;margin:3px 0}h2{font-size:18px;letter-spacing:-.4px}
p{color:#536572;line-height:1.5}header{margin-bottom:24px}
.stats{border-block:1px solid #bccace;padding:14px 0}
.stat strong{display:block;font-size:23px;font-weight:580;letter-spacing:-.55px}
.legend{justify-content:flex-start;gap:18px;margin:18px 0 14px;font-size:13px}
i{display:inline-block;width:11px;height:11px;margin-right:6px;border-radius:2px}
#bands{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(216px,100%),1fr));gap:12px}
article,section{background:white;border:1px solid #d6ddda;border-radius:9px;padding:16px}
article strong{font-size:18px}article small{letter-spacing:.4px}
svg{display:block;width:100%;height:165px;margin:10px 0}
article p{font-size:13px}article .row:last-child{border-top:1px solid #e2e8e8;padding-top:9px;font-size:13px}
path{transition:opacity .15s}path.active{stroke:#142a38;stroke-width:2px;vector-effect:non-scaling-stroke}
footer{display:grid;grid-template-columns:1.65fr 1fr;gap:16px;margin-top:20px}
section{padding:19px 23px}button{border:0;border-radius:4px;font:inherit;font-size:13px;cursor:pointer;color:inherit;padding:5px 9px;background:#edf1f0}
button:hover,button[aria-pressed=true]{background:#183849;color:white}
#list{margin-top:9px;display:grid;grid-template-columns:1fr 1fr;gap:5px}
#list button{display:flex;text-align:left;align-items:center;justify-content:space-between;padding:8px 10px;gap:8px}
#list span{font-size:12px;opacity:.9}#hint{margin-top:12px;font-size:13px}
#missing{font-weight:600;color:#9c4324;margin:9px 0 4px}
#notes p{font-size:14px}hr{border:0;border-top:1px solid #d6ddda;margin:14px 0}
#job{margin:0 0 18px;padding:14px 18px;border-left:4px solid #228674}
#job p{font-size:13px}#job .row{justify-content:flex-start}
#inventory{display:grid;grid-template-columns:1fr 1fr;gap:24px;margin-top:8px}
table{width:100%;font-size:13px;border-collapse:collapse;text-align:right}
td,th{padding:4px 2px;border-top:1px solid #e5ebea}
th{color:#55727b;font-weight:500}td:first-child,th:first-child{text-align:left}
@media(max-width:850px){footer,#list,#inventory{grid-template-columns:1fr}.stat{flex:1 0 40%}main{padding:20px}#inventory{gap:12px}#job{padding:10px}table{font-size:11px}}
""" + MillingView.Style + CoverageView.Style + ProgramView.Style + """
</style>
<main>
<header><div><div class="eyebrow">Aetheris &nbsp; / &nbsp; CAM study &nbsp; / &nbsp; 01</div><h1 id="model"></h1>
<p id="blank"></p></div><div class="eyebrow">XY sections &nbsp; · &nbsp; Viewed from +Z &nbsp; · &nbsp; mm</div></header>
<section id="job" hidden><div class="row" id="setups"></div><div id="inventory"></div></section>
<section id="program" hidden></section>
<section id="timing" hidden style="overflow:auto;margin-top:12px"></section>
<section id="coverage" hidden></section>
<section id="motion" hidden>
<div class="row"><h2>Compensated toolpaths</h2><div id="stages"></div><button id="zoom" aria-pressed="false">Inspect contact</button>
<div id="scrub"><button id="play">Play</button><input id="progress" aria-label="Cut progress" type="range" min="0" max="1000" value="1000"><output id="percent"></output></div></div>
<p>Pockets and raised islands only. See Setup replay for all passes, including drilling and the bore.</p>
<div id="charts"></div>
<div class="legend" id="key"></div><p id="pathNote"></p>
</section>
<div class="stats" id="stats"></div>
<div class="legend" id="legend"></div>
<div id="bands"></div>
<footer><section><div class="row"><h2>Trace a feature through the blank</h2><button id="reset">Show all</button></div>
<div id="list"></div><p id="hint" aria-live="polite"></p></section>
<section id="notes"><h2>Outside the section stack</h2><div id="missing"></div><p id="delta"></p>
<hr><h2>Access from above</h2><p id="shadow"></p></section></footer>
</main>
<script>
const data =
""" + json + """
;
const report=data.removal??data;
const $=id=>document.getElementById(id), blank=report.blank;
let setup=null;
const fmt=n=>(n===0?0:n).toLocaleString('en-US',{maximumFractionDigits:2});
function add(parent,tag,text){
  const el=document.createElement(tag);
  if(text!==undefined) el.textContent=text;
  parent.append(el);return el;
}
$('model').textContent=report.model+' · Removal regions';
$('blank').textContent='Blank '+[blank.width,blank.depth,blank.top-blank.bottom].join(' × ')+' mm · centered in XY · base at Z '+blank.bottom;
if(data.setups){
  $('job').hidden=false;
  document.querySelector('.eyebrow').textContent='Aetheris  /  CNC review  /  '+data.name;
  $('blank').textContent+=' · '+data.material;
  add($('setups'),'b','Work coordinates');
  for(const s of data.setups)add($('setups'),'button',s.name).onclick=()=>showSetup(s);
  add($('setups'),'p').id='frame';
}
function showSetup(s){
  setup=s;
  for(const b of $('setups').querySelectorAll('button')) b.setAttribute('aria-pressed',b.textContent===s.name);
  $('frame').textContent='Origin in part ['+s.partOrigin.map(fmt).join(', ')+'] · Clearance Z '+fmt(s.clearanceZ)+(data.controller?' · LinuxCNC software replay':' · Review only, no machine code');
  $('inventory').replaceChildren();
  function table(head,rows,parent=$('inventory')){
    const t=add(parent,'table');
    for(const row of [head,...rows]){
      const tr=add(t,'tr');
      for(const cell of row)add(tr,row===head?'th':'td',cell);
    }
  }
  table(['Assembly','Cutter','Flute','Projection','Holder'],s.tools.map(t=>['T'+t.slot+' '+t.name,
    t.cutter.kind+' Ø'+fmt(t.cutter.diameter),fmt(t.cutter.fluteLength),fmt(t.stickout),'Ø'+fmt(t.holderDiameter)]));
  table(['Policy','Tool','Step ↓','Step ↔','Wall','Floor'],[s.roughing,s.finishing,s.islandRoughing,s.islandFloor].filter(Boolean).map(p=>
    [p.name,p.tool,...[p.maxStepDown,p.maxStepOver,p.wallAllowance,p.floorAllowance].map(fmt)]));
  const timing=$('timing'), t=s.process?.timing, comparison=data.comparison;
  timing.replaceChildren();timing.hidden=false;
  const manufacturing=data.manufacturing;
  if(manufacturing?.checks.length){
    add(timing,'h2','Manufacturing checks');
    for(const c of manufacturing.checks){
      const title=add(timing,'h3',c.rule.field+' · '+c.verdict.outcome);
      title.title=c.rule.file+' · '+c.rule.line+':'+c.rule.column;
      add(timing,'p',c.message);
      add(timing,'p',c.scope);
    }
  }
  const bore=manufacturing?.boreCapability;
  if(bore){
    add(timing,'h2',bore.characteristic+' · Bore diameter');
    if(bore.minimum!=null && bore.maximum!=null)
      add(timing,'p',bore.operation+' · '+bore.minimum+'–'+bore.maximum+' mm · depth '+bore.depth+' mm');
    for(const trial of bore.trials){
      const d=trial.declaration, selected=bore.selected===d.name;
      add(timing,'h3',d.name+' · '+d.tool+' · '+(selected?'Selected':trial.planFailure?'Plan blocked':trial.size.outcome));
      add(timing,'p',d.source+' rev '+d.revision+' · '+d.machine+' · '+d.setup+' · '+d.operation+' · '+d.material);
      if(trial.target!=null){
        let line='Target Ø'+trial.target+' mm';
        if(trial.lower!=null) line+=' → '+trial.lower+'–'+trial.upper+' mm · margin '+trial.margin+' mm';
        if(trial.boreFeedMinutes!=null) line+=' · '+(60*trial.boreFeedMinutes).toFixed(2)+' s at feed';
        add(timing,'p',line);
      }
      add(timing,'p',trial.message);
      if(trial.planFailure) add(timing,'p',trial.planFailure);
    }
    add(timing,'h3','Outside the diameter check');
    for(const row of bore.otherControls)
      add(timing,'p',[row.aspect,...row.characteristics,row.verdict.outcome].join(' · '));
    const notes=add(timing,'details');
    add(notes,'summary','Review notes ('+bore.notes.length+')');
    for(const note of bore.notes) add(notes,'p',note);
  }
  add(timing,'h2','Programmed feed time');
  if(!t)add(timing,'p','Complete the motion program and supply feed rates to measure time.');
  else {
    const minutes=n=>n.toFixed(2)+' min';
    add(timing,'p',minutes(t.feedMinutes)+' at commanded feed · '+fmt(t.feedMm)+' mm feed · '+fmt(t.rapidMm)+' mm rapid');
    add(timing,'p','Excludes rapid time, acceleration, spindle transitions and tool changes. Actual cycle time depends on the machine.');
    const rows=manufacturing?.features.filter(r=>r.setup===s.name);
    if(rows?.length){
      add(timing,'h3','Feed by feature');
      table(['Feature','Minutes','Job share','Saved min'],rows.map(r=>[
        r.feature??'Shared work',r.feedMinutes.toFixed(2),r.sharePercent.toFixed(1)+'%',r.savedMinutes==null?'—':r.savedMinutes.toFixed(2)]),timing);
      for(const row of rows){
        const details=add(timing,'details');
        add(details,'summary',(row.feature??'Shared work')+' · '+row.passes.length+' passes');
        table(['Pass','Operation','Stage','Tool','Minutes'],row.passes.map(p=>[p.index+1,p.operation,p.stage,p.tool,p.feedMinutes.toFixed(2)]),details);
      }
    }
    if(data.schedule){
      const q=data.schedule, passes=s.process.passes;
      const slots=passes.filter((p,i)=>!i||p.slot!==passes[i-1].slot).map(p=>'T'+p.slot);
      add(timing,'h3','Pass order · '+q.originalSelections+' → '+slots.length+' tool selections');
      add(timing,'p',q.reason??'Grouped compatible passes after checking prerequisites and replaying stock.');
      add(timing,'p','Rapid travel · '+fmt(q.originalRapidMm)+' → '+fmt(t.rapidMm)+' mm · First tool included');
      add(timing,'p',slots.join(' → '));
    }
    if(comparison){
      const saved=comparison.baseline.feedMinutes-t.feedMinutes;
      add(timing,'h3',comparison.selected+' · '+minutes(saved)+' saved ('+fmt(100*saved/comparison.baseline.feedMinutes)+'%)');
      add(timing,'p','Island tools only. Figures cover the whole setup in the original pass order.');
      table(['Policies','Rough / floor tools','Feed','Rapid mm','Tool selections','Decision'],comparison.trials.map(r=>
        [r.name,r.roughTool+' / '+r.floorTool,r.feedMinutes==null?'—':minutes(r.feedMinutes),r.rapidMm==null?'—':fmt(r.rapidMm),
          r.toolSelections??'—',r.rejection??(r.name===comparison.selected?'Selected':'Verified')]),timing);
    }
    for(const path of s.paths){
      const e=path.stages[0]?.engagement;
      if(!e?.clearingTrials)continue;
      add(timing,'h3',path.feature+' · roughing comparison');
      add(timing,'p','First-depth contact on the advancing half of the cutter. Travel and air feed cover every roughing level, excluding the incoming transfer. Only the chosen path is posted.');
      table(['Path','Peak','95th percentile','Travel mm','Air feed mm','Reduced steps'],e.clearingTrials.map(r=>
        [r.strategy+(r.strategy===e.strategy?' · chosen':''),r.peakDegrees+'°',r.p95Degrees+'°',
          fmt(r.metrics.travelLength),fmt(r.metrics.airLength),r.reductions]),timing);
    }
    add(timing,'h3','Time by pass');
    table(['Operation','Pass','Tool','Feed mm','Rapid mm','Minutes','Share'],t.passes.map(p=>
      [p.operation,p.stage,p.tool,fmt(p.feedMm),fmt(p.rapidMm),p.feedMinutes.toFixed(2),fmt(100*p.feedMinutes/t.feedMinutes)+'%']),timing);
  }
  document.querySelectorAll('#bands article strong').forEach((label,i)=>{
    const b=s.transfer?report.bands[i]:s.bands[i];
    label.textContent=(s.transfer?'Part Z ':'Z ')+fmt(b.to)+' → '+fmt(b.from);
  });
  showPaths(s);
  showProgram(s);
  select(null);
  showCoverage(s);
}
for(const [title,value] of [['Blank',blank.volume],['Compose removal',report.removalVolume],['Retained by Compose',report.composeVolume],['Finished STEP',report.stepVolume],['Difference',report.residualVolume]]){
  const el=add($('stats'),'div');el.className='stat';add(el,'small',title+' · mm³');add(el,'strong',fmt(value));
}
const colors={Keep:'#213f50',Layer:'#f4c771',Exterior:'#f4c771',Pocket:'#29b9a3',Hole:'#a093ea',Other:'#5da6d7',Shadow:'#ef5244'};
for(const [key,label] of Object.entries({Keep:'Retain',Exterior:'Clear stock',Pocket:'Pocket',Hole:'Hole / seat',Other:'Other cut',Shadow:'Blocked from +Z'})){
  if(key==='Other'&&!report.bands.some(b=>b.regions.some(r=>r.kind===key)))continue;
  add($('legend'),'span',label).prepend(Object.assign(document.createElement('i'),{style:'background:'+colors[key]}));
}
const paths=[];
for(const [b,band] of report.bands.entries()){
  const card=add($('bands'),'article'), row=add(card,'div');row.className='row';
  add(row,'strong','Z '+band.to+' → '+band.from);add(row,'small',fmt(band.to-band.from)+' mm');
  const svg=document.createElementNS('http://www.w3.org/2000/svg','svg');card.append(svg);
  const box=[-blank.width/2,-blank.depth/2,blank.width,blank.depth];svg.setAttribute('viewBox',box.join(' '));
  function shape(tag,attributes,parent=svg){
    const node=document.createElementNS(svg.namespaceURI,tag);parent.append(node);
    for(const [k,v] of Object.entries(attributes))node.setAttribute(k,v);
    return node;
  }
  shape('rect',{x:box[0],y:box[1],width:box[2],height:box[3],fill:colors.Keep});
  const group=shape('g',{transform:'scale(1 -1)','fill-rule':'evenodd'});
  for(const [r,region] of band.regions.entries()){
    const node=shape('path',{d:region.path,fill:colors[region.kind]},group);
    const ops=region.boundaries.map(b=>b.operation);
    shape('title',{},node).textContent=(ops.join(', ')||'Full layer')+' · '+fmt(region.area)+' mm²';
    paths.push({node,ops,b,r,volume:region.area*(band.to-band.from)+(region.conicalVolume??0)});
  }
  if(band.shadowPath)shape('path',{d:band.shadowPath,fill:colors.Shadow},group);
  const summary=add(card,'div');summary.className='row';
  add(summary,'b',fmt(band.volume)+' mm³');add(summary,'p',band.regions.length+' region'+(band.regions.length===1?'':'s'));
}
const buttons=[];
function select(feature,operation){
  let volume=0,shared=false;
  for(const {node,ops,b,r,volume:v} of paths){
    const active=operation?operation.shares.some(s=>s.band===b&&s.region===r):feature&&ops.some(op=>feature.operations.includes(op));
    node.style.opacity=(!feature&&!operation?.shares.length||active)?1:.15;node.classList.toggle('active',!!active);
    if(active&&feature){volume+=v;shared||=ops.some(op=>!feature.operations.includes(op));}
  }
  for(const [button,f] of buttons)button.setAttribute('aria-pressed',feature===f);
  if(operation){
    $('hint').textContent=operation.id+(operation.shares.length?' · '+fmt(operation.volume)+' mm³ assigned. Highlighted regions may also contain shares of another operation.':' · No isolated section region.');
    return;
  }
  const z=setup?.transfer?0:setup?.origin[2]??0,hole=setup?.transfer?null:setup?.holes.find(h=>h.name===feature?.name);
  $('hint').textContent=feature ? feature.name+' · Z '+fmt(feature.from-z)+' to '+fmt(feature.to-z)+
    (feature.x==null?'':' · XY ('+fmt(hole?.x??feature.x)+', '+fmt(hole?.y??feature.y)+')')+' · '+fmt(volume)+' mm³ in '+(shared?'shared ':'')+'adjacent removal regions.'+
    (hole?' Drill diameter match only · '+(hole.matchingDrills.join(', ')||'none')+'.':'')
    :'Select a boundary owner to highlight adjacent cuts. Heights describe geometry, not the order of operations.';
}
for(const f of report.features){
  const button=add($('list'),'button');add(button,'b',f.name);
  add(button,'span',f.diameter!=null?'Ø'+f.diameter+(f.seatDiameter!=null?' / Ø'+f.seatDiameter+' × '+(f.sinkAngle!=null?fmt(f.sinkAngle)+'°':fmt(f.seatDepth)):''):f.kind+' · '+fmt(f.to-f.from)+' mm');
  buttons.push([button,f]);button.onclick=()=>select(button.getAttribute('aria-pressed')==='true'?null:f);
}
$('reset').onclick=()=>select(null);select(null);
""" + MillingView.Script + CoverageView.Script + ProgramView.Script + """
if(data.setups)showSetup(data.setups.find(s=>s.name===data.verification?.failedSetup)??data.setups.find(s=>s.flipped)??data.setups[0]);
$('missing').textContent=report.outsideStack.map(f=>f.name+' · '+f.kind+(f.extent==null?'':' '+f.extent+' mm')+(f.target?' on '+f.target:'')).join(' / ')||'No unmatched feature receipts';
$('delta').textContent='Compose volume minus reimported STEP volume is '+fmt(report.residualVolume)+' mm³. This net difference cannot locate every local change.';
$('shadow').textContent=fmt(report.shadowVolume)+' mm³ of removal lies below retained material. This checks vertical rays only. Full assembly collisions and workholding remain untested.';
</script>
</html>
""";
}
