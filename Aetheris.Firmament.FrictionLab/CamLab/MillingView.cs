namespace Aetheris.Firmament.FrictionLab.CamLab;

internal static class MillingView
{
    internal const string Style = """
#motion{margin-bottom:20px;padding:18px 20px}
#charts{display:flex;gap:14px;flex-wrap:wrap;margin-top:15px}
#charts article{padding:0;overflow:hidden;flex:1 1 215px}
#charts article.island{flex:2.35 1 420px}
#charts svg{height:318px;margin:0;background:#152d39}
#charts b{display:block;padding:10px 14px}
#charts p{font-size:13px;padding:8px 14px}
#charts .metrics{font-size:12px;padding-top:0;color:#476270}
#charts .elevation{height:54px;background:#203e4a;border-top:1px solid #476270}
#charts .readout{display:block;background:#203e4a;color:white;padding:6px 12px;font:12px monospace}
#charts .stock{color:#146a61;font-size:12px;padding-top:0}
#charts .row{gap:2px;padding-right:10px}
#charts select{font:13px system-ui;color:#183849;padding:3px;border:1px solid #c9d4d9;background:white;border-radius:4px}
#stages,#scrub{display:flex;align-items:center;gap:6px}
#scrub input{accent-color:#198475;width:150px}#percent{width:42px;font:13px monospace}
#key{margin:14px 0 6px}#pathNote{font-size:13px}
#charts .blocked{padding:16px;color:#96351d;background:#fff4ee}
@media(max-width:600px){#charts article.island{flex-basis:100%}#charts svg{height:290px}#motion{padding:10px}#stages button{padding:6px}}
""";

    internal const string Script = """
const motion=$('motion'),charts=$('charts'),progress=$('progress'),play=$('play');
let draws=[],frameId=0;
const zoom=$('zoom');
zoom.onclick=()=>{
  const detail=zoom.getAttribute('aria-pressed')!=='true';
  zoom.setAttribute('aria-pressed',detail);
  zoom.textContent=detail?'Fit paths':'Inspect contact';
  for(const svg of charts.querySelectorAll('svg[data-fit]'))svg.setAttribute('viewBox',detail?svg.dataset.detail:svg.dataset.fit);
  seek();
};
function stop(){cancelAnimationFrame(frameId);frameId=0;play.textContent='Play'}
function seek(){
  const f=progress.value/1000;
  $('percent').textContent=Math.round(f*100)+'%';
  draws.forEach(fn=>fn(f));
}
progress.oninput=()=>{stop();seek()};
play.onclick=()=>{
  if(frameId){stop();return}
  const start=performance.now()-(+progress.value===1000?0:progress.value*9);
  play.textContent='Pause';
  function tick(now){
    progress.value=(now-start)/9;seek();
    if(+progress.value===1000)stop();else frameId=requestAnimationFrame(tick);
  }
  frameId=requestAnimationFrame(tick);
};
function showPaths(s){
  stop();
  motion.hidden=!s.paths?.length;
  if(motion.hidden)return;
  $('stages').replaceChildren();$('key').replaceChildren();
  for(const [label,color] of [['Target','#ebaa55'],['Prior cut','#738b96'],['Swept disk','#98dfcb'],['Centerline','#18675f'],['Contour','#183f94'],['Entry / link','#ce4571'],['Clearance','#6685df'],['Cutter','#f87348']])
    add($('key'),'span',label).prepend(Object.assign(document.createElement('i'),{style:'background:'+color}));
  for(const [key,label] of [['Rough','Rough'],['Wall','Finish walls'],['Floor','Finish floor']]){
    const button=add($('stages'),'button',label);
    button.onclick=()=>{
      stop();progress.value=1000;draws=[];charts.replaceChildren();
      for(const b of $('stages').children)b.setAttribute('aria-pressed',b===button);
      let missed=0,samples=0;
      for(const path of [...s.paths].sort((a,b)=>a.kind===b.kind?0:a.kind==='Pocket'?-1:1)){
        const article=add(charts,'article');
        if(path.kind==='Island')article.className='island';
        const row=add(article,'div');row.className='row';add(row,'b',path.feature+' · '+path.kind);
        const stage=path.stages.find(t=>t.kind===key);
        if(!stage){add(article,'p',path.refusal||'No pass at this depth.').className='blocked';continue}
        const levels=add(row,'select');levels.setAttribute('aria-label',path.feature+' work Z');
        for(const z of stage.depths)add(levels,'option','Z '+fmt(z));
        levels.selectedIndex=stage.depths.length-1;
        levels.onchange=()=>{stop();progress.value=0;seek()};
        missed+=stage.check.missedSamples;samples+=stage.check.interiorSamples;
        drawPath(article,path,stage,s.origin,levels,s.clearanceZ);
        add(article,'p','Ø'+fmt(stage.diameter)+' · Path R'+fmt(stage.pathRadius)+' · Wall '+fmt(stage.check.wallClearance)+' mm');
        add(article,'p',(stage.restOnly?'Rest contour':'All levels')+' · '+fmt(stage.cuttingLength)+' mm XY · '+fmt(stage.travelLength)+' mm total').className='metrics';
      }
      $('pathNote').textContent=(samples?fmt(missed)+' misses in '+fmt(samples)+' sampled points. ':'Wall pass only. ')+
        'Each card replays one level by distance. The strip below shows work Z. Stock is nominal at level end. Facing, drilling, outside profiling and fixtures are excluded.';
      seek();
    };
  }
  $('stages').firstChild.click();
}
function drawPath(card,path,stage,origin,levels,clearance){
  function node(parent,type,attrs={}){
    const n=document.createElementNS('http://www.w3.org/2000/svg',type);
    for(const [k,v] of Object.entries(attrs))n.setAttribute(k,v);
    parent.append(n);return n;
  }
  const svg=node(card,'svg',{'aria-label':path.feature+' compensated paths',role:'img'});
  const g=node(svg,'g',{transform:'scale(1 -1)'});
  const region=node(g,'path',{d:path.targetPath,transform:'translate('+(-origin[0])+' '+(-origin[1])+')',fill:'#ebaa55','fill-rule':'evenodd'});
  const box=region.getBBox(),pad=stage.diameter*1.25+1;
  svg.dataset.fit=[box.x-origin[0]-pad,origin[1]-box.y-box.height-pad,box.width+2*pad,box.height+2*pad].join(' ');
  // Place the lens between the actual corner centerline and the design wall.
  const arc=stage.chains.at(-1).find(m=>m.center);
  const angle=Math.atan2(arc.start.y-arc.center.y,arc.start.x-arc.center.x)+arc.sweep/2;
  const distance=stage.pathRadius+(path.kind==='Island'?-1:1)*stage.offset/2;
  const x=arc.center.x+Math.cos(angle)*distance,y=arc.center.y+Math.sin(angle)*distance;
  svg.dataset.detail=[x-pad,-y-pad,2*pad,2*pad].join(' ');
  svg.setAttribute('viewBox',zoom.getAttribute('aria-pressed')==='true'?svg.dataset.detail:svg.dataset.fit);
  const group=node(g,'g',{fill:'none','stroke-linecap':'round','stroke-linejoin':'round'});
  const lines=node(g,'g',{fill:'none','stroke-linecap':'round','stroke-linejoin':'round'});
  const xy=p=>p.x+' '+p.y;
  function pathData(chain){
    const d='M'+xy(chain[0].start)+chain.map(m=>{
      if(!m.center)return 'L'+xy(m.end);
      const r=Math.hypot(m.start.x-m.center.x,m.start.y-m.center.y);
      return 'A'+r+' '+r+' 0 '+(Math.abs(m.sweep)>Math.PI?1:0)+' '+(m.sweep>0?1:0)+' '+xy(m.end);
    }).join('');
    return d;
  }
  if(stage.kind==='Wall'||stage.restOnly){
    const rough=path.stages[0];
    for(const chain of rough.chains)node(group,'path',{d:pathData(chain),stroke:'#738b96','stroke-width':rough.diameter});
  }
  const chains=stage.chains.map((chain,i)=>{
    const d=pathData(chain),rim=i===stage.chains.length-1;
    const sweep=node(group,'path',{d,stroke:'#98dfcb','stroke-width':stage.diameter});
    const line=node(lines,'path',{d,stroke:rim?'#183f94':'#18675f','stroke-width':rim?1.9:1.1,'vector-effect':'non-scaling-stroke'});
    return {sweep,line,length:sweep.getTotalLength()};
  });
  node(g,'path',{d:path.targetPath,transform:region.getAttribute('transform'),fill:'none',stroke:'#f4f7f4','stroke-width':1,'vector-effect':'non-scaling-stroke'});
  const cutter=node(g,'circle',{r:stage.diameter/2,fill:'#f8734844',stroke:'#ff6b36','stroke-width':2,'vector-effect':'non-scaling-stroke'});
  const dot=node(g,'circle',{r:stage.diameter/14,fill:'#ff6b36'});
  const profile=node(card,'svg',{class:'elevation',viewBox:'0 0 300 54',preserveAspectRatio:'none','aria-label':'Work Z by distance'});
  const guides=node(profile,'g',{}),overlay=node(g,'g',{'pointer-events':'none'});
  const cursor=node(profile,'line',{y1:0,y2:54,stroke:'#ff9c57','stroke-width':2});
  const readout=add(card,'span');readout.className='readout';
  const stock=add(card,'p');stock.className='stock';
  let last=-1,segments,total;
  function prepare(index){
    last=index;segments=[];overlay.replaceChildren();guides.replaceChildren();
    const z=stage.depths[index],balance=stage.stock[index];
    stock.textContent='After Z '+fmt(z)+' · '+fmt(balance.remainingVolume)+' mm³ left';
    const links=stage.links.filter(m=>m.level===index);
    for(let i=0;i<=chains.length;i++){
      for(const link of links.filter(m=>m.beforeChain===i)){
        const color=['Traverse','Retract','Outside','Approach','OpenCore'].includes(link.kind)?'#91aaff':'#ce4571';
        const trace=node(overlay,'line',{x1:link.start.x,y1:link.start.y,stroke:color,'stroke-width':1.7,
          'stroke-dasharray':link.kind==='Traverse'?'5 4':'none','vector-effect':'non-scaling-stroke'});
        segments.push({...link,trace,color});
      }
      if(i<chains.length)segments.push({...chains[i],startZ:z,endZ:z,kind:i===chains.length-1?'Contour':'Raster',color:'#98dfcb'});
    }
    total=segments.reduce((sum,c)=>sum+c.length,0);
    const y=h=>5+44*(clearance-h)/(clearance-path.floor);
    let at=0;
    for(const c of segments){
      node(guides,'line',{x1:at*300/total,y1:y(c.startZ),x2:(at+c.length)*300/total,y2:y(c.endZ),stroke:c.color,'stroke-width':2});
      at+=c.length;
    }
  }
  draws.push(f=>{
    if(last!==levels.selectedIndex)prepare(levels.selectedIndex);
    let at=f*total;
    cursor.setAttribute('x1',300*f);cursor.setAttribute('x2',300*f);
    if(f===1)readout.textContent='Retracted · Z '+fmt(clearance)+' mm';
    for(const c of segments){
      const n=Math.max(0,Math.min(at,c.length));
      const ratio=n/c.length;
      if(at>=0&&at<c.length)readout.textContent=c.kind+' · Z '+fmt(c.startZ+ratio*(c.endZ-c.startZ))+' mm';
      if(c.trace){
        const x=c.start.x+ratio*(c.end.x-c.start.x),y=c.start.y+ratio*(c.end.y-c.start.y);
        c.trace.style.visibility=at<0?'hidden':'visible';
        c.trace.setAttribute('x2',x);c.trace.setAttribute('y2',y);
        if(at>=0&&at<c.length)for(const el of [cutter,dot]){el.setAttribute('cx',x);el.setAttribute('cy',y)}
        at-=c.length;
        continue;
      }
      for(const el of [c.sweep,c.line]){
        el.style.visibility=at<0?'hidden':'visible';
        el.style.strokeDasharray='none';
      }
      if(at>=0&&at<c.length){
        // Measure in model units for the disk, screen units for the non-scaling centerline.
        c.sweep.style.strokeDasharray=n+' '+(c.length+1);
        const scale=Math.abs(svg.getScreenCTM().a);
        c.line.style.strokeDasharray=n*scale+' '+(c.length+1)*scale;
        const p=c.sweep.getPointAtLength(n);
        for(const el of [cutter,dot]){el.setAttribute('cx',p.x);el.setAttribute('cy',p.y)}
      }
      at-=c.length;
    }
    cutter.style.visibility=dot.style.visibility=f===1?'hidden':'visible';
  });
}
window.addEventListener('resize',seek);
""";
}
