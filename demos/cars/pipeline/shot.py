"""python3 shot.py model.glb out.png view[,view..] [w h]  views: f34 r34 side front rear top low d34"""
import http.server,threading,sys,os,json
from playwright.sync_api import sync_playwright
T=os.environ.get('THREE','/home/claude/helioscad/node_modules/three').rstrip('/')+'/'
H='''<!doctype html><body style="margin:0;background:#888"><script type="importmap">{"imports":{"three":"/t/build/three.module.js","three/addons/":"/t/examples/jsm/"}}</script><script type="module">
import * as THREE from 'three';import {GLTFLoader} from 'three/addons/loaders/GLTFLoader.js';
const W=%d,Hh=%d,r=new THREE.WebGLRenderer({antialias:true,preserveDrawingBuffer:true});r.setSize(W,Hh);document.body.append(r.domElement);r.toneMapping=THREE.ACESFilmicToneMapping;r.toneMappingExposure=.95;r.shadowMap.enabled=true;r.shadowMap.type=THREE.PCFSoftShadowMap;
const s=new THREE.Scene();s.background=new THREE.Color('#5d6166');
// studio: dark room, long softboxes, so highlights show surface quality
const e=new THREE.Scene();const room=new THREE.Mesh(new THREE.SphereGeometry(30,32,16),new THREE.ShaderMaterial({side:1,vertexShader:'varying vec3 p;void main(){p=position;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}',fragmentShader:'varying vec3 p;void main(){float h=normalize(p).y;vec3 c=mix(vec3(.10,.10,.105),vec3(.42,.45,.5),smoothstep(-.05,.5,h));gl_FragColor=vec4(c,1.);}'}));e.add(room);
const box=(x,y,z,w,h,i)=>{const m=new THREE.Mesh(new THREE.PlaneGeometry(w,h),new THREE.ShaderMaterial({side:2,transparent:true,depthWrite:false,uniforms:{i:{value:i}},vertexShader:'varying vec2 u;void main(){u=uv;gl_Position=projectionMatrix*modelViewMatrix*vec4(position,1.);}',fragmentShader:'varying vec2 u;uniform float i;void main(){vec2 d=min(u,1.-u);float a=smoothstep(0.,.18,d.x)*smoothstep(0.,.18,d.y);gl_FragColor=vec4(vec3(i),a);}'}));m.position.set(x,y,z);m.lookAt(0,0,0);e.add(m)};
box(0,14,0,5,22,9);box(13,6,0,20,2.2,7);box(-13,6,0,20,2.2,7);box(0,5,-15,9,2,5);box(0,5,15,9,2,5);
const pm=new THREE.PMREMGenerator(r);s.environment=pm.fromScene(e,0,.1,100,{size:1024}).texture;
const l=new THREE.DirectionalLight(0xffffff,1.6);l.position.set(2.5,6,-1.5);l.castShadow=true;l.shadow.mapSize.set(2048,2048);Object.assign(l.shadow.camera,{left:-3,right:3,top:3,bottom:-3});l.shadow.bias=-.0004;l.shadow.normalBias=.01;l.shadow.radius=6;s.add(l);
const g=new THREE.Mesh(new THREE.PlaneGeometry(40,40),new THREE.MeshStandardMaterial({color:'#3c3f43',roughness:.55}));g.rotation.x=-Math.PI/2;g.receiveShadow=true;s.add(g);
const m=(await new GLTFLoader().loadAsync('/m.glb')).scene;m.traverse(o=>{if(o.isMesh){o.castShadow=o.receiveShadow=true;if(%d){o.material=new THREE.MeshStandardMaterial({color:'#aaa',roughness:.55,metalness:0,side:2})}if(%d&&o.material.name=='Paint'){o.material=new THREE.ShaderMaterial({side:2,vertexShader:'varying vec3 n,p;void main(){n=normalMatrix*normal;vec4 q=modelViewMatrix*vec4(position,1.);p=q.xyz;gl_Position=projectionMatrix*q;}',fragmentShader:'varying vec3 n,p;uniform mat4 viewMatrix;void main(){vec3 R=reflect(normalize(p),normalize(n));R=(vec4(R,0.)*viewMatrix).xyz;float a=sin(atan(R.y,length(R.xz))*40.);float k=smoothstep(-.15,.15,a);gl_FragColor=vec4(vec3(k*.85+.08),1.);}'.replace('uniform mat4 viewMatrix;','')})}}});s.add(m);
const b=new THREE.Box3().setFromObject(m);g.position.y=b.min.y;window.info=[...b.min.toArray(),...b.max.toArray(),r.info.render.triangles];
const c=new THREE.PerspectiveCamera(17,W/Hh,.05,100);const C=b.getCenter(new THREE.Vector3());
const V={f34:[4.9,1.7,-7.6],r34:[4.7,2.3,7.7],side:[10.5,1.0,0],front:[0,1.1,-9.5],rear:[0,1.4,9.5],top:[.01,11.5,0],low:[3.4,.55,-6.2],d34:[-6.2,3.6,-6.2],cf:[2.2,1.1,-3.4],cr:[2.3,1.4,3.5],cw:[3.6,.7,-1.6],lamp:[1.9,1.0,-3.6],arch:[3.0,.7,-2.4],rq:[2.6,1.0,3.9],name:[.55,.95,4.3],sill:[3.6,.6,-.3]};
window.shoot=(k)=>{const q=V[k];c.position.set(...q);const f=k=='cf'?[.35,.55,-1.7]:k=='cr'?[.35,.65,1.7]:(k=='cw'||k=='arch')?[.8,.45,-1.1]:k=='lamp'?[.62,.62,-1.85]:k=='rq'?[.5,.55,1.8]:k=='name'?[0,.66,2.15]:k=='sill'?[.86,.45,0]:[C.x,C.y*.92,C.z];if(k=='top'){c.up.set(0,0,-1)}else c.up.set(0,1,0);c.lookAt(...f);r.render(s,c);window.tri=r.info.render.triangles;return r.domElement.toDataURL('image/png')};window.ok=1;</script>'''
def render(glb,out,views,w=900,h=560,clay=0,zebra=0,cols=2):
    class R(http.server.SimpleHTTPRequestHandler):
        extensions_map={**http.server.SimpleHTTPRequestHandler.extensions_map,'.js':'text/javascript'}
        def log_message(self,*a):pass
        def translate_path(self,p): return glb if p=='/m.glb' else T+p[3:].split('?')[0]
        def do_GET(self):
            if self.path=='/':
                b=(H%(w,h,clay,zebra)).encode();self.send_response(200);self.send_header('Content-Type','text/html');self.end_headers();self.wfile.write(b)
            else: super().do_GET()
    s=http.server.ThreadingHTTPServer(('127.0.0.1',0),R);threading.Thread(target=s.serve_forever,daemon=True).start()
    import base64,cv2,numpy as np;ims=[]
    with sync_playwright() as p:
        b=p.chromium.launch(args=['--no-sandbox','--use-gl=angle','--use-angle=swiftshader','--enable-unsafe-swiftshader','--ignore-gpu-blocklist']);g=b.new_page(viewport={'width':w,'height':h});g.on('console',lambda m:m.type=='error' and print('LOG',m.text[:300]));g.on('pageerror',lambda e:print('ERR',e));g.goto(f'http://127.0.0.1:{s.server_address[1]}/');g.wait_for_function('window.ok',timeout=60000)
        for v in views:
            u=g.evaluate('v=>shoot(v)',v);ims.append(cv2.imdecode(np.frombuffer(base64.b64decode(u.split(',')[1]),np.uint8),1))
        print('bounds',[round(x,2) for x in g.evaluate('info')],'tris',g.evaluate('tri'));b.close()
    while len(ims)%cols: ims.append(np.zeros_like(ims[0]))
    cv2.imwrite(out,np.vstack([np.hstack(ims[i:i+cols]) for i in range(0,len(ims),cols)]))
if __name__=='__main__':
    a=sys.argv;f=a[4:] ;render(os.path.abspath(a[1]),a[2],a[3].split(','),clay='clay' in f,zebra='zebra' in f)
