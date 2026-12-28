namespace Aetheris.Firmament.FrictionLab.CamLab;

internal static class ProgramView
{
    internal const string Style = """
#program{margin-bottom:18px;font-size:13px}
#program .views{display:grid;grid-template-columns:repeat(auto-fit,minmax(min(345px,100%),1fr));gap:10px;margin:14px 0}
#program canvas{display:block;width:100%;background:#142e38;border-radius:6px}
#program .passes{display:flex;gap:6px;flex-wrap:wrap;margin-top:12px}
#program input{flex:1;min-width:90px;accent-color:#19796b}
#program output{font:13px ui-monospace,Consolas,monospace}
#program p{margin-top:8px}
#program button:first-child{min-width:65px}
#stockCheck{margin:12px 0;padding:12px 14px;background:#fff4e2;border-left:3px solid #b35823}
#stockCheck.ok{background:#edf6f3;border-color:#228674}
#stockCheck p{margin-top:4px}
#processCheck{padding:4px 0 10px;border-bottom:1px solid #d6ddda}
#processCheck strong{color:#156657}
#processCheck.blocked strong,#processCheck.blocked p{color:#9c4324}
#passSettings{font-variant-numeric:tabular-nums;color:#294d5a}
""";

    internal const string Script = """
let replayFrame=0;
function showProgram(s){
  cancelAnimationFrame(replayFrame);replayFrame=0;
  const root=$('program'), run=s.program;
  root.replaceChildren();root.hidden=!run;
  if(!run)return;
  const head=add(root,'div');head.className='row';
  add(head,'h2','Setup replay');
  const events=run.events;
  const v=data.verification;
  const blocked=v?.failedSetup===s.name && v.findings.some(f=>f.fixtureContact);
  if(s.transfer){
    const t=s.transfer, handoff=v?.transfer;
    const panel=add(root,'div');
    add(panel,'h3',s.flipped?'OP20 · Turn 180° about X':'OP10 · Prepare the seating face');
    add(panel,'p','Keep X, reverse Y and Z. Seat the finished top on both ledges. Reset G54 at the center of the raw back face.');
    add(panel,'p','Before OP20, check '+t.datumHole+' at work XY ('+fmt(t.datumXY.x)+', '+fmt(t.datumXY.y)+') mm. Stop if the position differs.');
    if(handoff)add(panel,'p',fmt(handoff.remainingVolume)+' mm³ after OP10 · '+fmt(handoff.throughColumns)+' open columns · '+(handoff.problem?'Reseating failed':'Both seats checked'));
    add(panel,'button',s.flipped?'Review OP10':'Review the flip and OP20').onclick=()=>showSetup(data.setups[s.flipped?0:1]);
  }
  add(head,'b',events.length+' events · '+(blocked?'Fixture clearance failed':run.errors.length?'Replay failed':run.ready?'Motion checked':'Partial paths only'));
  const check=add(root,'div');check.id='stockCheck';
  add(check,'b',blocked?'Post blocked · fixture clearance': 'Stock against final STEP · '+(v?.status??'Unchecked'));
  if(v?.verified)check.className='ok';
  if(!v)add(check,'p','Resolve outstanding operations and declare travel limits, then build with --require-verified.');
  if(v?.columns&&!blocked){
    add(check,'p',fmt(v.columns)+' columns at '+fmt(v.pitch)+' mm · XY comparison within '+(Math.ceil(v.horizontalBound*1000)/1000)+' mm · Geometric review only.');
    if(v.verified||v.events===events.length)add(check,'p','Removal in mm³ · STEP '+fmt(blank.volume-report.stepVolume)+' · Swept estimate '+fmt(v.removed)+' · Bounds '+fmt(v.removalLower)+' – '+fmt(v.removalUpper));
  }
  for(const f of v?.findings??[]){
    const p=f.witness;
    add(check,'p',(f.fixtureContact?'':(f.eventNumber?'#'+f.eventNumber+' · ':'')+(f.operation?f.operation+' · ':''))+f.message+
      (p?' Work XYZ ('+[p.xy.x,p.xy.y,p.z].map(fmt).join(', ')+') mm':'')+(f.targetZ!=null?' · STEP Z '+fmt(f.targetZ)+' mm':''));
  }
  const process=s.process;
  if(process){
    const panel=add(root,'div');panel.id='processCheck';
    if(!process.ready)panel.className='blocked';
    add(panel,'strong','Process · '+(process.ready?'Checked':'Blocked'));
    add(panel,'span','  ·  '+(s.machine?.name??'No machine selected')+'  ·  '+process.toolChanges+' tool selections  ·  '+process.passes.filter(p=>p.ready).length+' of '+process.passes.length+' passes ready');
    for(const f of process.findings)add(panel,'p',f.message);
    if(data.controller){
      const r=data.controller;
      add(panel,'p',r.dialect+' · '+r.frame+' · '+r.events+' events replayed · '+(r.clockwiseArcs+r.counterclockwiseArcs)+' arcs · Decoded stock '+r.stock.status);
      add(panel,'p','Software review only. Confirm work offsets, tool table, change positions and inspection requirements separately.');
    }else if(data.planReady)add(panel,'p','Plan ready for software review. No controller output requested.');
  }
  if(run.errors.length){add(root,'p',run.errors.join(' '));return}
  if(!events.length){add(root,'p','No motion to review. Check the operation dependencies below.');return}
  const passes=add(root,'div');passes.className='passes';
  const passInfo=add(root,'p');
  const settings=add(root,'p');settings.id='passSettings';
  const views=add(root,'div');views.className='views';
  const controls=add(root,'div');controls.className='row';
  const single=add(controls,'button','Play pass'),result=add(controls,'button','Show result');
  const play=add(controls,'button','Play'),slider=add(controls,'input'),read=add(controls,'output');
  slider.type='range';slider.min=0;slider.max=10000;slider.setAttribute('aria-label','Setup progress');
  const tools=new Map(s.tools.map(t=>[t.name,t]));
  const stockX=-blank.width/2-s.origin[0], stockY=-blank.depth/2-s.origin[1];
  const top=(s.flipped?-blank.bottom:blank.top)-s.origin[2],bottom=(s.flipped?-s.transfer.finishedTop:blank.bottom)-s.origin[2],cycle=s.plateCycle;
  const pad=cycle?.profile?.support,exit=cycle?.reliefs[0];
  const section=exit&&!pad&&s.holes.length===1&&run.ready;
  const vise=cycle?.vise, finding=blocked?v.findings.find(f=>f.fixtureContact):null, hit=finding?.fixtureContact;
  const jaws=vise?[vise.fixed,vise.moving]:[];
  const fixture=vise?[...vise.hardware.slice().reverse(),...jaws.flatMap(j=>[j.support,j.wall])]:[];
  if(vise){
    add(root,'h3',vise.name+' · '+fmt(vise.opening)+' mm between backs · '+fmt(vise.grip)+' mm grip · '+fmt(vise.clearance)+' mm clearance');
    for(const [i,jaw] of jaws.entries()){
      const line=add(root,'p');
      add(line,'b',i?'Moving jaw (−Y)':'Fixed jaw (+Y)');
      add(line,'span',' · '+fmt(jaw.seat)+' mm seat'+(jaw.limitingHole?' to clear '+jaw.limitingHole:'')+
        ' · '+fmt(jaw.contactArea)+' mm² nominal contact · ');
      const link=add(line,'a','Save jaw source');
      link.href='data:text/plain;charset=utf-8,'+encodeURIComponent(jaw.source);
      link.download=(s.transfer?s.name+'-':'')+jaw.name+'.firmament';
    }
    add(root,'p','Gold cutter · silver shank · blue holder. Jaw forces, fasteners and machine motion outside the program require separate review.');
  }
  add(root,'p','Work coordinates in mm. Teal shows feed, dashed blue shows rapid travel. Playback is illustrative. '+
    (pad?'The raised pad stays bonded inside the finished outline through release. Amber rings show the cutter envelope. Bond strength and cutting loads are unverified.':
    section?'Section through the hole shows facing at pass end and the drill point inside the backing relief.':'Review only. Check coverage below before relying on individual paths.'));
  function view(label,x,y,w,h){
    const canvas=add(views,'canvas');canvas.width=1280;canvas.height=640;canvas.setAttribute('aria-label',label);
    const c=canvas.getContext('2d'), scale=Math.min(1150/w,520/h);
    return ()=>{
      c.resetTransform();c.clearRect(0,0,1280,640);c.fillStyle='#b1d0d3';c.font='bold 22px monospace';c.fillText(label,24,36);
      c.translate(640,335);c.scale(scale,-scale);c.translate(-x-w/2,-y-h/2);
      return c;
    };
  }
  let x0=stockX,x1=stockX+blank.width,y0=stockY,y1=stockY+blank.depth;
  for(const m of events){x0=Math.min(x0,m.to.xy.x);x1=Math.max(x1,m.to.xy.x);y0=Math.min(y0,m.to.xy.y);y1=Math.max(y1,m.to.xy.y)}
  if(vise){
    const r=Math.max(...s.tools.map(t=>t.cutter.diameter))/2;
    x0-=r;x1+=r;y0-=r;y1+=r;
    for(const b of fixture){
      if(b.name==='Vise bed')continue;
      x0=Math.min(x0,b.x0);x1=Math.max(x1,b.x1);y0=Math.min(y0,b.y0);y1=Math.max(y1,b.y1);
    }
  }
  const plan=view('XY  /  TOP',x0,y0,x1-x0,y1-y0);
  const vy0=vise&&Math.min(...fixture.map(b=>b.y0)),vy1=vise&&Math.max(...fixture.map(b=>b.y1));
  const vz0=vise&&Math.min(...fixture.map(b=>b.z0));
  const vz1=vise&&Math.max(s.clearanceZ+Math.max(...s.tools.map(t=>t.stickout))+10,...fixture.map(b=>b.z1));
  const viseView=vise&&view('YZ  /  VISE     −Y  MOVING                          FIXED  +Y',vy0,vz0,vy1-vy0,vz1-vz0);
  function hardware(g,side,warning){
    for(const b of fixture){
      const wall=b.name.endsWith('wall'),shelf=b.name.endsWith('support');
      if(!side&&b.name==='Vise bed')continue;
      g.fillStyle=warning&&hit.obstacle===b.name?'#fe644b':wall?'#58b1a2':shelf?'#347f78':'#536d7b';
      g.strokeStyle='#142e38';g.lineWidth=.28;
      const rect=side?[b.y0,b.z0,b.y1-b.y0,b.z1-b.z0]:[b.x0,b.y0,b.x1-b.x0,b.y1-b.y0];
      g.fillRect(...rect);g.strokeRect(...rect);
    }
  }
  const side=section&&view('XZ  /  Y '+fmt(s.holes[0].y),stockX,bottom-exit.depth-1,blank.width,s.clearanceZ-bottom+exit.depth+3);
  const support=pad&&view('SUPPORT  /  '+fmt(pad.width)+' × '+fmt(pad.depth)+' × '+fmt(pad.height)+' mm   ·   '+cycle.reliefs.length+' RELIEFS',x0,y0,x1-x0,y1-y0);
  const profile=report.bands.flatMap(b=>b.regions).find(r=>r.boundaries.some(v=>v.kind==='Base'));
  const spans=[];
  for(let i=0;i<events.length;i++){
    const m=events[i];
    if(m.kind==='Begin'){
      const label={BoreRough:'Rough bore',BoreFinish:'Finish bore'}[m.stage]??m.stage;
      const button=add(passes,'button','T'+tools.get(m.tool).slot+' · '+(m.feature?m.feature+' / ':'')+label);
      spans.push({i,button,length:0});
    }
    if(!spans.length)continue;
    const span=spans.at(-1);
    if(m.kind==='End')span.end=i;
    span.length+=m.length;
  }
  if(!spans.length)return;
  // Give each pass equal scrub width so an axial cut stays visible next to long rasters.
  let selected=0;
  for(const [k,a] of spans.entries())a.button.onclick=()=>{
    pause();
    slider.value=Math.round(10000*k/spans.length);
    draw(k,undefined,k);
  };
  result.onclick=()=>{
    const k=selected,a=spans[k];
    pause();
    const end=a.end-(events[a.end-2].kind==='Lead'?3:2);
    const at=a.length-events.slice(end+1,a.end).reduce((sum,m)=>sum+m.length,0);
    slider.value=Math.round(10000*(k+at/a.length)/spans.length);draw(k,end);
  };
  single.onclick=()=>{
    pause();
    play.textContent='Pause';
    const k=selected,start=performance.now();
    function tick(now){
      // Hold the selected pass even at its exact end, independent of slider rounding.
      const t=Math.max(0,Math.min(1,(now-start)/3400));
      slider.value=10000*(k+t)/spans.length;
      draw(k,undefined,k+t);
      if(t===1)pause();else replayFrame=requestAnimationFrame(tick);
    }
    tick(start);
  };
  function draw(passIndex,stopAt,progress=Number(slider.value)/10000*spans.length,contact=false){
    const k=passIndex??Math.min(spans.length-1,Math.floor(progress)), span=spans[k];
    selected=k;
    spans.forEach((a,j)=>a.button.setAttribute('aria-pressed',k===j));
    const offset=s.flipped?data.setups[0].program.events.filter(e=>e.kind==='End').length:0;
    const pass=v?.passes[k+offset];
    passInfo.textContent=pass?'Pass '+(k+1)+' · '+pass.operation+' · '+pass.stage+' · Estimated removal over this pass '+fmt(pass.removed)+' mm³':'';
    const planned=process?.passes[k],cut=events[span.i].cutting;
    settings.textContent=planned?'Group '+planned.orderGroup+' · T'+planned.slot+' '+planned.tool+' · '+planned.strategy+
      (planned.ready?'':' · Blocked')+(planned.blockedBy.length?' · Waiting for '+planned.blockedBy.join(', '):'')+
      (cut?' · '+cut.name+' · '+fmt(cut.rpm)+' rpm · Feed '+fmt(cut.feedMmPerMin)+' mm/min · Entry '+fmt(cut.entryMmPerMin)+' mm/min · Coolant '+cut.coolant:' · No cutting data'):'';
    let rest=(progress-k)*span.length;
    const c=plan();
    if(vise)hardware(c,false,contact);
    c.fillStyle='#47616a';c.fillRect(stockX,stockY,blank.width,blank.depth);
    if(s.flipped && v?.transfer){
      c.fillStyle='#142e38';
      const pitch=v.pitch;
      for(const row of v.transfer.throughRuns)
        c.fillRect(stockX+row.start*pitch,stockY+blank.depth-(row.row+1)*pitch,row.count*pitch,pitch);
      const datum=s.transfer.datumXY;
      c.beginPath();c.arc(datum.x,datum.y,4.5,0,2*Math.PI);
      c.lineWidth=.45;c.strokeStyle='#f7c658';c.stroke();
    }
    let level=top,pose=events[span.i].from, current=events[span.i], index=span.i;
    const cuts=[];
    for(let i=1;i<span.end;i++){
      const m=events[i];
      if(m.kind==='End'&&m.stage==='Face')level=events[i-1].from.z;
      if(m.mode==='State')continue;
      const axial=['Drill','Counterbore','Countersink','BoreRough','BoreFinish'].includes(m.kind);
      if(pad&&i<span.i&&!axial&&(m.stage==='Face'||m.mode==='Rapid'||m.stage==='Rough'))continue;
      const t=contact&&i===stopAt?hit.fraction:i<span.i||stopAt!=null?1:Math.min(1,rest/(m.length||1));
      const a=m.from.xy,b=m.to.xy;
      let x=a.x+t*(b.x-a.x),y=a.y+t*(b.y-a.y),z=m.from.z+t*(m.to.z-m.from.z);
      c.beginPath();c.moveTo(a.x,a.y);
      if(m.center){
        const p=m.center,r=Math.hypot(a.x-p.x,a.y-p.y),angle=Math.atan2(a.y-p.y,a.x-p.x);
        c.arc(p.x,p.y,r,angle,angle+m.sweep*t,m.sweep<0);
        x=p.x+r*Math.cos(angle+m.sweep*t);y=p.y+r*Math.sin(angle+m.sweep*t);
      }else c.lineTo(x,y);
      const rapid=m.mode==='Rapid';
      c.lineWidth=blank.width/450;c.strokeStyle=i<span.i?'#6b8991':rapid?'#93bafa':'#74ebcd';
      c.setLineDash(rapid?[blank.width/90,blank.width/90]:[]);c.stroke();
      if(axial){
        const tool=tools.get(m.tool).cutter,angle=tool.pointAngle;
        const seat=m.kind==='Counterbore'||m.kind==='Countersink';
        const r=m.kind==='Countersink'?Math.min(tool.diameter/2,tool.tipDiameter/2+(m.from.z-z)*Math.tan(angle*Math.PI/360)):tool.diameter/2;
        cuts.push({x,y,z,r,tip:angle?r/Math.tan(angle*Math.PI/360):0});
        c.fillStyle=seat?'#9fc5c9':'#142e38';
        c.beginPath();c.arc(x,y,r,0,2*Math.PI);c.fill();
        if(seat){
          const drill=cuts.find(p=>p.x===x&&p.y===y&&p.tip>0);
          if(drill){c.fillStyle='#142e38';c.beginPath();c.arc(x,y,drill.r,0,2*Math.PI);c.fill()}
        }
      }
      if(i<span.i)continue;
      current=m;index=i;pose={xy:{x,y},z};rest-=m.length;
      if(t<1||i===stopAt)break;
    }
    const cutter=tools.get(current.tool).cutter,r=cutter.diameter/2;
    c.setLineDash([]);c.beginPath();c.arc(pose.xy.x,pose.xy.y,r,0,2*Math.PI);
    c.fillStyle='#ffb96685';c.fill();c.strokeStyle='#ffbe62';c.lineWidth=blank.width/240;c.stroke();
    if(viseView){
      const g=viseView(),tool=tools.get(current.tool);
      hardware(g,true,contact);
      g.fillStyle='#b6d4d2';g.fillRect(stockY,bottom,blank.depth,level-bottom);
      const y=pose.xy.y,z=pose.z;
      const color=(name,safe)=>contact&&hit.component===name?'#fe644b':safe;
      g.fillStyle=color('holder','#79aaf5');
      g.fillRect(y-tool.holderDiameter/2,z+tool.stickout,tool.holderDiameter,9);
      const shank=tool.shankDiameter??cutter.diameter;
      g.fillStyle=color('shank','#d6d9e0');g.fillRect(y-shank/2,z+cutter.fluteLength,shank,tool.stickout-cutter.fluteLength);
      g.fillStyle=color('cutter','#ffbe62');
      const flat=(cutter.tipDiameter??0)/2,point=cutter.pointAngle?(r-flat)/Math.tan(cutter.pointAngle*Math.PI/360):0;
      g.beginPath();g.moveTo(y-flat,z);g.lineTo(y+flat,z);g.lineTo(y+r,z+point);
      g.lineTo(y+r,z+cutter.fluteLength);g.lineTo(y-r,z+cutter.fluteLength);g.lineTo(y-r,z+point);g.fill();
      g.strokeStyle='#182c36';g.lineWidth=.2;g.closePath();g.stroke();
    }
    if(support){
      const g=support();
      g.fillStyle='#47616a';g.fillRect(stockX,stockY,blank.width,blank.depth);
      if(profile){
        g.save();g.translate(-s.origin[0],-s.origin[1]);g.fillStyle='#263f4b';
        g.fill(new Path2D(profile.path),'evenodd');g.restore();
      }
      g.fillStyle='#6bc4ac';g.fillRect(pad.center.x-pad.width/2,pad.center.y-pad.depth/2,pad.width,pad.depth);
      g.lineWidth=blank.width/360;
      for(const v of cycle.reliefs){
        g.beginPath();g.arc(v.center.x,v.center.y,v.diameter/2,0,2*Math.PI);g.fillStyle='#142e38';g.fill();
      }
      for(const h of s.holes){
        g.beginPath();g.arc(h.x,h.y,h.diameter/2,0,2*Math.PI);g.strokeStyle='#bbd4da';g.stroke();
      }
      g.beginPath();g.arc(pose.xy.x,pose.xy.y,r,0,2*Math.PI);g.strokeStyle='#ffbe62';g.stroke();
    }
    if(side){
      const g=side();
      g.fillStyle='#617783';g.fillRect(stockX,bottom-exit.depth-1,blank.width,exit.depth+1);
      const relief=Math.sqrt((exit.diameter/2)**2-(exit.center.y-s.holes[0].y)**2);
      g.fillStyle='#142e38';g.fillRect(exit.center.x-relief,bottom-exit.depth,2*relief,exit.depth);
      g.fillStyle='#9dc9c5';g.fillRect(stockX,bottom,blank.width,level-bottom);
      function tool(x,z,r,tip,color){
        g.fillStyle=color;g.beginPath();g.moveTo(x,z);g.lineTo(x-r,z+tip);g.lineTo(x-r,s.clearanceZ+3);
        g.lineTo(x+r,s.clearanceZ+3);g.lineTo(x+r,z+tip);g.closePath();g.fill();
      }
      for(const cut of cuts)tool(cut.x,cut.z,cut.r,cut.tip,'#142e38');
      if(current.stage!=='Face')tool(pose.xy.x,pose.z,r,cutter.pointAngle?r/Math.tan(cutter.pointAngle*Math.PI/360):0,'#ffbc63');
    }
    read.textContent='#'+(index+1)+'  '+current.kind+'   X '+fmt(pose.xy.x)+'   Y '+fmt(pose.xy.y)+'   Z '+fmt(pose.z);
  }
  function pause(){cancelAnimationFrame(replayFrame);replayFrame=0;play.textContent='Play'}
  slider.oninput=()=>{pause();draw()};
  play.onclick=()=>{
    if(replayFrame){pause();return}
    play.textContent='Pause';
    const duration=spans.length*3400,start=performance.now()-(slider.value==10000?0:slider.value/10000*duration);
    function tick(now){
      slider.value=(now-start)*10000/duration;draw();
      if(slider.value==10000)pause();else replayFrame=requestAnimationFrame(tick);
    }
    replayFrame=requestAnimationFrame(tick);
  };
  if(hit){
    const jump=add(check,'button','Show first clearance failure');
    jump.onclick=()=>{
      pause();
      const i=finding.eventNumber-1,k=spans.findIndex(a=>a.i<=i&&a.end>=i);
      if(k<0)return;
      const span=spans[k],at=events.slice(span.i,i).reduce((sum,m)=>sum+m.length,0)+hit.fraction*events[i].length;
      slider.value=10000*(k+at/span.length)/spans.length;
      draw(k,i,undefined,true);
    };
    jump.click();
  }else{slider.value=10000;draw()}
}
""";
}
