using System.Text.Json;
using Aetheris.Kernel.Core.Brep;
using Aetheris.Kernel.Core.Math;
using Aetheris.Kernel.Firmament.Cnc;

namespace Aetheris.CLI;

internal static class InspectionFixtureView
{
    private static readonly JsonSerializerOptions ViewOptions = new(JsonSerializerDefaults.Web);
    // Display polylines never participate in the clearance calculation.
    private static IEnumerable<Point3D[]> Edges(BrepBody body)
    {
        foreach (var edge in body.Topology.Edges)
        {
            if (body.TryGetEdgeCurveGeometry(edge.Id,out var curve) && curve?.Circle3 is { } circle &&
                body.Bindings.TryGetEdgeBinding(edge.Id,out var binding) && binding.TrimInterval is { } t)
                yield return Enumerable.Range(0,65).Select(i=>circle.Evaluate(t.Start+(t.End-t.Start)*i/64)).ToArray();
            else if (body.TryGetVertexPoint(edge.StartVertexId,out var a) && body.TryGetVertexPoint(edge.EndVertexId,out var b))
                yield return [a,b];
        }
    }

    internal static string Render(FixtureReview report,BrepBody body) => $$$"""
<!doctype html>
<html lang="en"><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
<title>Inspection nest · Aetheris</title>
<style>
*{box-sizing:border-box}body{margin:0;background:#f5f6f2;color:#1a3034;font:14px/1.45 system-ui,sans-serif}
main{max-width:1420px;margin:auto;padding:22px 3vw}header,nav,footer{display:flex;align-items:center;gap:18px;flex-wrap:wrap}
h1{font-size:25px;margin:0 auto 0 0;font-weight:620;letter-spacing:-.8px}b{font-weight:620}
small,.mono{font:12px/1.6 ui-monospace,Consolas,monospace;letter-spacing:.04em}
a{color:#006760}section{display:grid;grid-template-columns:minmax(290px,30%) 1fr;gap:18px;margin:18px 0}
aside,article{border:1px solid #c9d3d1;background:white;border-radius:8px;overflow:hidden}
aside{display:flex;flex-direction:column}article{padding:18px}nav{padding:12px;background:#e4eae7}
button{color:inherit;font:inherit;background:white;cursor:pointer;border:1px solid #bcc9c7;border-radius:5px;padding:5px 11px}
button:hover{background:#eff5f3}#list{overflow:auto;max-height:660px;flex:auto;height:0;min-height:300px}
#list button{text-align:left;display:block;width:100%;border:0;border-radius:0;border-bottom:1px solid #e2e6e5;padding:9px 13px;overflow-wrap:anywhere}
#list button.active{background:#d6eeea;box-shadow:inset 4px 0 teal}#list small{display:block;color:#536568}
.warn{color:#ab4013}.good{color:#00675e}h2{font-size:18px;margin:0 0 4px;overflow-wrap:anywhere}
#views{display:flex;gap:8px;align-items:center;background:#f6f9f8;border:1px solid #dde4e1;margin:14px 0}
svg{display:block;width:100%;max-height:405px}#views>div{padding:9px;min-width:0}
#views>div:first-child{width:62%}#views>div+div{width:38%}
#route{display:flex;align-items:center;gap:8px;flex-wrap:wrap}#xyz{margin-left:auto}
#rank{display:flex;flex-wrap:wrap;gap:20px;padding:12px 0;border-bottom:1px solid #c9d3d1}
#problems:not(:empty),#reason:not(:empty){margin-top:10px;background:#ffefe5;padding:10px;white-space:pre-line}
footer{font-size:13px;color:#4e6263}details{margin-top:12px}summary{cursor:pointer}
@media(max-width:850px){section{grid-template-columns:1fr}#list{min-height:180px}#views{display:block}#views>div:first-child,#views>div+div{width:100%}}
</style>
<main>
<header><h1>Inspection nest</h1><small>3–2–1 &nbsp; / &nbsp; NOMINAL &nbsp; / &nbsp; mm</small>
<a href="fixture.firmament" download>Download source</a><a href="inspection.json">Evidence</a><span id="step"></span></header>
<div id="rank"></div><div id="problems" class="warn"></div>
<section>
<aside><nav><b id="coverage"></b><label><input type="checkbox" id="filter"> Needs review</label></nav><div id="list"></div></aside>
<article>
<h2 id="name"></h2><div id="info"></div><div id="reason" class="warn"></div>
<div id="views"><div><small>PLAN · X / Y</small><svg id="plan"></svg></div><div><small id="sideTitle"></small><svg id="side"></svg></div></div>
<div id="route"><button id="prev" aria-label="Previous point">←</button><b id="count"></b><button id="next" aria-label="Next point">→</button><span class="mono" id="xyz"></span></div>
<p id="probe"></p>
<small><span style="color:#087b73">● Pads</span> &nbsp; <span style="color:#4956a3">● Stops</span> &nbsp; <span style="color:#c25208">● Touch &amp; approach</span> &nbsp; <span style="color:#a31c45">━ Stem</span></small>
<details><summary>Locator coordinates</summary><pre id="locator"></pre></details>
</article></section>
<footer id="limits"></footer><details><summary id="extra"></summary><div id="notes"></div></details>
</main>
<script>
const r={{{JsonSerializer.Serialize(report,ViewOptions)}}}, edges={{{JsonSerializer.Serialize(Edges(body),ViewOptions)}}};
const $=id=>document.getElementById(id), text=(id,value)=>$(id).textContent=value, fixed=x=>+x.toFixed(3);
const rows=r.checks, flagged=c=>!c.reachable||c.review, p=r.probe, ls=r.locators;
let active=Math.max(0,rows.findIndex(flagged)), index=0;
text('coverage',rows.filter(c=>c.reachable).length+' / '+rows.length+' reachable');
text('rank',(r.located?'Seated':'Location failed')+'   ·   Rank '+r.rankByDatum[2]+'/6     |     '+
    [0,3,5].map((l,i)=>ls[l].datum+'   '+(3-i)+(i===2?' stop':' contacts')+'   →   '+(r.seatedConstraints[i]||('rank '+r.rankByDatum[i]))).join('     /     '));
$('rank').style.whiteSpace='pre-wrap';
if(r.geometryOnly)document.querySelector('h1').textContent='Inspection nest · Access trial';
text('problems',r.problems.join('\n'));
if(r.located)$('step').innerHTML='<a href="fixture.step" download>Nest STEP</a>';
text('limits',r.assumptions+' Views are projections. Overlap in one view does not imply contact.');
text('extra',r.notes.length+' notes for separate review  ·  '+r.omitted.length+' geometric rows outside selection');
for(const line of [...r.notes.map(n=>n.name+' · '+n.note),...r.omitted]){const e=document.createElement('p');e.textContent=line;$('notes').append(e)}
const coord=q=>[q.x,q.y,q.z].map(fixed).join('  /  ');
text('locator',ls.map(l=>l.datum+'   '+l.post.name.padEnd(10)+' XYZ  '+coord(l.contact)).join('\n'));
function draw(id,hits,t){
 const top=id==='plan', horiz=!top&&t&&Math.abs(t.entry.y-t.center.y)>0.001?'y':'x', vert=top?'y':'z';
 if(!top)text('sideTitle','ELEVATION · '+horiz.toUpperCase()+' / Z');
 const x=q=>q[horiz], y=q=>-q[vert], xy=q=>x(q)+','+y(q);
 const b=r.plate, corners=[{x:b.x0,y:b.y0,z:b.bottom},{x:b.x1,y:b.y1,z:b.top}];
 const pts=[...edges.flat(),...corners,...(t?[t.entry,t.center,t.stemEnd]:[])];
 const range=f=>pts.reduce(([a,b],q)=>[Math.min(a,f(q)),Math.max(b,f(q))],[Infinity,-Infinity]);
 const [x0,x1]=range(x),[y0,y1]=range(y),u=(x1-x0)/154;
 const svg=$(id);svg.setAttribute('viewBox',[x0-u*6,y0-u*6,x1-x0+u*12,y1-y0+u*12].join(' '));
 function line(points,color,width,dash=''){return '<polyline fill="none" stroke="'+color+'" stroke-width="'+width+'" stroke-dasharray="'+dash+'" points="'+points.map(xy).join(' ')+'"/>'}
 function circle(q,radius,col){return '<circle cx="'+x(q)+'" cy="'+y(q)+'" r="'+radius+'" fill="'+col+'"/>'}
 const rect=(a,b,w,h,c)=>'<rect x="'+a+'" y="'+b+'" width="'+w+'" height="'+h+'" fill="'+c+'"/>';
 let out=rect(x(corners[0]),y(corners[1]),x(corners[1])-x(corners[0]),y(corners[0])-y(corners[1]),'#dce4e4');
 out+=edges.map(e=>line(e,'#465e68',u*(top ? .32 : .58))).join('');
 if(top)out+=line([0,1,2,0].map(i=>ls[i].contact),'#087b73',u*.35,'1 1');
 ls.forEach((l,i)=>{
    const a=l.post,col=l.problem?'#c63216':i<3?'#087b73':'#4956a3';
    out+=top?circle(a,a.radius,col):rect(x(a)-a.radius,-a.top,2*a.radius,a.top-b.top,col);
    if(top)out+='<text x="'+a.x+'" y="'+(-a.y+u)+'" font-size="'+u*2.9+'" fill="white" text-anchor="middle">'+(i+1)+'</text>';
 });
 for(const q of hits)out+=circle(q.contact,u*.85,'#df7219');
 if(t){
    out+=line([t.entry,t.approach,t.center],'#d45d02',u*.62,'1.4 0.7')+line([t.stemEnd,t.center],'#a31c45',p.stemDiameter);
    out+=circle(t.center,p.ballDiameter/2,'#fb9927')+circle(t.contact,.46*u,'#832c00');
 }
 svg.innerHTML=out;
}
function show(){
 const c=rows[active],item=c.item,h=c.touches,t=h[index];
 for(const el of $('list').children) el.classList.toggle('active',+el.value===active);
 text('name',item.name+'   /   '+item.kind);
 text('info',[item.bundle,item.nominal!=null?item.nominal+' mm':null,item.plus!=null?'+'+item.plus+' / −'+item.minus:null,
    item.zoneTolerance!=null?'Zone '+item.zoneTolerance+' mm':null,item.datumReferences.join(' | '),item.modifiers.join(' '),c.reachable?'Access found':'Access unresolved'].filter(Boolean).join('   ·   '));
 text('reason',[c.review,...c.blockers].filter(Boolean).join('\n'));
 draw('plan',h,t);draw('side',h,t);
 text('count',t?(index+1)+' / '+h.length+'   ·   '+t.site+'   ·   '+t.surface:'No touch found');
 text('xyz',t?'XYZ   '+coord(t.contact):'');
 for(const button of ['prev','next'])$(button).disabled=h.length<2;
 text('probe','Ø'+p.ballDiameter+' ball   ·   Ø'+p.stemDiameter+' stem   ·   '+p.reach+' mm reach'+(t?(t.center.z===t.stemEnd.z?'   ·   Side entry':'   ·   Top entry'):''));
}
function menu(){
 $('list').replaceChildren();
 rows.forEach((c,i)=>{
    if($('filter').checked&&!flagged(c))return;
    const e=document.createElement('button'), s=document.createElement('small');
    e.value=i;e.textContent=c.item.name;s.textContent=c.item.kind+'  ·  '+(flagged(c)?'Review':c.touches.length+' hits');
    e.className=flagged(c)?'warn':'';e.append(s);e.onclick=()=>{active=i;index=0;show()};$('list').append(e);
 });
 if($('filter').checked){active=rows.findIndex(flagged);index=0}
 show();$('list').querySelector('.active')?.scrollIntoView({block:'nearest'});
}
$('filter').disabled=!rows.some(flagged);$('filter').onchange=menu;
function step(d){let n=rows[active].touches.length;if(n){index=(index+d+n)%n;show()}}
$('prev').onclick=()=>step(-1);$('next').onclick=()=>step(1);menu();
</script></html>
""";
}
