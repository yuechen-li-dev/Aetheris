import re
s=open('shot.py').read();i=s.index("    for j in jobs:");exec(s[:i].replace("sys.argv[1]","'[]'").replace("json.loads(sys.argv[2]) if len(sys.argv)>2 else [760,860]","[500,400]").replace("?still","")+'''
    r=g.evaluate("""async()=>{const m=window.mara,o=[];document.getElementById('hair').value=.05;const j=m.mara.locks,rest=ms=>new Promise(r=>setTimeout(r,ms));for(const n of Object.keys(m.mix)){m.takePose(n);await rest(1500);let t=performance.now();for(let i=0;i<120;i++){t+=16.7;m.st.sit=0;const R=m.mara.render;m.mara.render=(c,w,s,q)=>{s.seat=m.mara.body.update(s.pose);j.arms(m.mara.body.bars(),m.mara.body.restBars);j.step(s,q);return 0};m.step(t);m.mara.render=R}let bad=0,far=0;for(let i=0;i<j.now.length;i++){if(!isFinite(j.now[i]))bad++;far=Math.max(far,Math.abs(j.now[i]-j.goal[i]))}let t0=performance.now();for(let i=0;i<60;i++){m.mara.body.update(m.st.pose);j.arms(m.mara.body.bars(),m.mara.body.restBars);j.last=0;j.step(m.st,1/60+1e-6)}o.push([n,'bad',bad,'hair from combed cm',far.toFixed(1),'ms/frame',((performance.now()-t0)/60).toFixed(2),'stopped',m.mara.owner.stopped])}return o}""")
    for x in r: print(x)
    print(g.inner_text('#note'));b.close()
''')
