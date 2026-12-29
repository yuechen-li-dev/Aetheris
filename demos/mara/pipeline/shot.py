import sys,json,threading,functools,http.server,os,base64
from playwright.sync_api import sync_playwright
W=http.server.SimpleHTTPRequestHandler;W.log_message=lambda *a:None;W.extensions_map['.wgsl']='text/plain'
s=http.server.ThreadingHTTPServer(('127.0.0.1',0),functools.partial(W,directory='../web'));threading.Thread(target=s.serve_forever,daemon=True).start()
A=['--no-sandbox','--enable-unsafe-webgpu','--enable-features=Vulkan,WebGPU','--use-webgpu-adapter=swiftshader','--use-vulkan=swiftshader','--ignore-gpu-blocklist']
three=open('../../../Aetheris.Web.Runtime/telos/node_modules/three/build/three.module.min.js','rb').read();core=open('../../../Aetheris.Web.Runtime/telos/node_modules/three/build/three.core.min.js','rb').read()
jobs=json.loads(sys.argv[1]);size=json.loads(sys.argv[2]) if len(sys.argv)>2 else [760,860]
with sync_playwright() as p:
    b=p.chromium.launch(args=A);g=b.new_page(viewport={'width':size[0],'height':size[1]})
    g.route('**/three.module.min.js',lambda r:r.fulfill(body=three,content_type='text/javascript'));g.route('**/three.core.min.js',lambda r:r.fulfill(body=core,content_type='text/javascript'));g.route('**/fonts.*/**',lambda r:r.abort())
    g.on('console',lambda m:m.type in('error','warning') and 'fonts' not in m.text and print('LOG',m.text[:700]));g.on('pageerror',lambda x:print('ERR',str(x)[:400]))
    g.goto(f'http://127.0.0.1:{s.server_address[1]}/index.html?still');g.wait_for_function('window.mara||!document.getElementById("bar").checkVisibility()',timeout=120000)
    if not g.evaluate('!!window.mara'): print(g.inner_text('#note'));sys.exit()
    for j in jobs:
        u=g.evaluate('''async j=>{const m=window.mara;document.getElementById('hair').value=j.hair??1;document.getElementById('lofts').checked=!!j.lofts;document.querySelector(`#styles [data-style=${j.style??'long'}]`).click();document.getElementById('wind').value=j.wind??0;document.getElementById('light').value=j.light??-0.72;m.pick(j.face??'Neutral');if(j.cam){m.camera.position.set(...j.cam);m.camera.target.set(...(j.at??[0,158.5,2]));m.camera.update()}let t=performance.now();m.mara.locks.ready=false;m.mara.locks.seat=null;m.takePose(j.pose??'Relaxed');for(const k in m.mix)m.mix[k]=k===(j.pose??'Relaxed')?1:0;for(const k in j.bend??{})m.bend[k]=m.eased[k]=j.bend[k];if(j.view)m[j.view]();const R=m.mara.render;m.mara.render=(c,w,s)=>{s.seat=m.mara.body.update(s.pose);return 0};for(let i=0;i<60;i++)m.step(t+=33);m.mara.render=R;if(j.w)for(const k in j.w)m.now[m.names.indexOf(k)]=j.w[k];m.step(t+1);if(j.play){const z=m.st,L=m.mara.locks;z.wind=j.wind??0;z.style='long';let T=t/1000;L.last=T;L.seat=null;for(let i=0;i<j.play;i++){T+=1/60;z.yaw=(j.turn??0)*Math.sin(i/j.play*Math.PI*(j.half??2));L.step(z,T)}const Y=z.yaw,st=L.step;L.step=()=>0;const e=m.mara.render;m.mara.render=(c,w,s,q)=>{s.yaw=Y;return e.call(m.mara,c,w,s,q)};m.step(t+=2);m.mara.render=e;L.step=st}const u=document.getElementById('view').toDataURL('image/png');await m.mara.owner.device.queue.onSubmittedWorkDone();return u}''',j)
        open(f"w_{j['n']}.png",'wb').write(base64.b64decode(u.split(',')[1]))
    if len(sys.argv)>3:
        for w,h in((390,780),(1280,760)):
            g.set_viewport_size({'width':w,'height':h});g.wait_for_timeout(300);g.evaluate("()=>{mara.whole();mara.step(performance.now()+50);mara.whole();mara.step(performance.now()+90)}");g.wait_for_timeout(9000);g.screenshot(path=f'ui_{w}.png');print(w,g.evaluate('document.documentElement.scrollWidth'))
    b.close()
