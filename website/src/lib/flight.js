import { way4 } from './way.js';
// The opening flight: a 3D rocket comes from far away at the bottom of the screen, makes one lap round the globe,
// and lands as the app icon. way.js picks the curve for each screen.
// The orbit is one ellipse centred on the globe, the same one the icon's own trail lies on.
// Units: the icon's 1024 square. Everything drawn comes from the icon's own layers.
const RD=Math.PI/180,CX=518.5,CY=515.5,GR=321,A=39*RD,EA=1.39*GR,EB=.38*GR,RAT=EB/EA,DEEP=Math.sqrt(1-RAT*RAT),DOCK=278.7,CURL=135;
// start on screen (ring half-lengths from the globe), where it joins the ring, camera distance, how small it starts, first heading, rise towards the viewer, speed, length, when the perspective eases off
let JOIN,START,OPEN,TAU,CAM,REL,WAY,PACE,FULL,V0;
const cl=(v,a=0,b=1)=>Math.max(a,Math.min(b,v)),sm=v=>(v=cl(v),v*v*(3-2*v));
// the lap is a true circle seen at a slant
const flat=d=>[Math.cos(d*RD),Math.sin(d*RD),d*RD+Math.PI/2];
const cA=Math.cos(A),sA=Math.sin(A);
const turn3=(u,w)=>[u*cA-w*RAT*sA,u*sA+w*RAT*cA,-w*DEEP]; // y up, z towards the viewer
// The way in is a free curve in space, from far away below to the ring: same place, direction and bend where they meet.
const way=([X,Y,,,m,ha,hz,sp])=>{const c=Math.cos(JOIN*RD),s=Math.sin(JOIN*RD),E=turn3(c,s),V=turn3(-s,c),S=[X/m,Y/m,CAM*(1-1/m)],p=Math.cos(hz*RD),W=[Math.cos(ha*RD)*p,Math.sin(ha*RD)*p,Math.sin(hz*RD)].map(v=>v*sp);
return[0,1,2].map(i=>{const v0=W[i]*TAU,v1=V[i]*TAU,a=-E[i]*TAU*TAU,D=E[i]-S[i];return[S[i],v0,0,10*D-6*v0-4*v1+a/2,-15*D+8*v0+7*v1-a,6*D-3*v0-3*v1+a/2]})};
const smooth=v=>(v=cl(v),v*v*v*(v*(v*6-15)+10));
// place and direction in space (globe centre 0, ring half-length 1, z towards the viewer) and how strong the camera's perspective is
const space=d=>{if(d>=JOIN){const[u,w,h]=flat(d);return{P:turn3(u,w),V:turn3(Math.cos(h),Math.sin(h)),K:0}}const s=1+(d-JOIN)*RD/TAU,e=Math.max(s,0);
return{P:WAY.map(c=>((((c[5]*e+c[4])*e+c[3])*e+c[2])*e+c[1])*e+c[0]+(s-e)*c[1]),V:WAY.map(c=>((((5*c[5]*e+4*c[4])*e+3*c[3])*e+2*c[2])*e+c[1])/TAU),K:(1-smooth((s-REL)/(1-REL)))/CAM}};
const spot=d=>{const{P,K}=space(d),m=1/Math.max(.02,1-K*P[2]);return[CX+P[0]*m*EA,CY-P[1]*m*EA,P[2],m]};
const grow=d=>sm((d-148)/(DOCK-148));
const real=d=>.345*(1+.16*cl(space(d).P[2],-1,.96))*(1-grow(d))+grow(d),size=d=>real(d)*spot(d)[3]; // 1 = the size in the icon
/** How long the whole flight takes, in seconds. This is the one value to change for a faster or slower flight. */
export const TOTAL=4;
// its parts: a short wait, the way in and the lap (slowing down over EASE at the end), then the turn into the icon, which starts just before the rocket stops
const PULL=1.1,LONG=TOTAL,LEAD=.025*TOTAL,SETTLE=.14*TOTAL,LAND=LONG-SETTLE,FLY=LAND-LEAD+.045*TOTAL,EASE=.3*FLY,TAIL=1+.35*cl((8.4-TOTAL)/4.4);
// steady pace round the ring; on the way in the time follows the distance on screen, so far away it seems slower
const route=o=>{[,,JOIN,CAM]=o;TAU=o[8];REL=o[9];START=JOIN-TAU/RD;OPEN=JOIN-6;WAY=way(o);const v=d=>{const a=spot(d-.2),b=spot(d+.2);return Math.hypot(a[0]-b[0],a[1]-b[1])/.4},r=v(JOIN+30);PACE=[[START,0]];let s=0;for(let d=START;d<DOCK;d+=.25){s+=.25*(1+(Math.min(3,PULL*Math.pow(v(d)/r,.62))-1)*(1-sm((d-JOIN+45)/60)));PACE.push([d+.25,s])}FULL=s;V0=FULL/(FLY-EASE/2)};
const when=t=>{let s;if(t<=FLY-EASE)s=V0*Math.max(0,t);else{const q=cl((t-FLY+EASE)/EASE);s=V0*(FLY-EASE)+V0*EASE*(q/2+Math.sin(Math.PI*q)/(2*Math.PI))}let a=0,b=PACE.length-1;while(b-a>1){const m=a+b>>1;PACE[m][1]<=s?a=m:b=m}const k=cl((s-PACE[a][1])/(PACE[b][1]-PACE[a][1]||1));return Math.min(DOCK,PACE[a][0]+(PACE[b][0]-PACE[a][0])*k)};
const norm=v=>{const l=Math.hypot(...v);return v.map(x=>x/l)},cross=(a,b)=>[a[1]*b[2]-a[2]*b[1],a[2]*b[0]-a[0]*b[2],a[0]*b[1]-a[1]*b[0]];
let BANK=-14;const HOME=40.9*RD,PN=norm([-sA*DEEP,cA*DEEP,RAT]);
const frame=(d,ring)=>{let T=norm(space(d).V),B=PN;if(!ring){const g=sm((d-205)/(DOCK-205));if(g>0){T=norm(T.map((v,i)=>v*(1-g)+[Math.cos(HOME),Math.sin(HOME),0][i]*g));B=B.map((v,i)=>v*(1-g)+[-Math.sin(HOME),Math.cos(HOME),0][i]*g)}}
const k=B[0]*T[0]+B[1]*T[1]+B[2]*T[2];B=norm(B.map((v,i)=>v-T[i]*k));let N=cross(T,B);const a=ring?0:BANK*RD*(1-sm((d-START)/(JOIN-START)));if(a){const c=Math.cos(a),s=Math.sin(a);[B,N]=[B.map((v,i)=>v*c+N[i]*s),N.map((v,i)=>v*c-B[i]*s)]}return{T,B,N}};
const arc=(p,q,r)=>{const[ax,ay]=p,[bx,by]=q,[cx,cy]=r,d=2*(ax*(by-cy)+bx*(cy-ay)+cx*(ay-by)),s=v=>v[0]**2+v[1]**2,x=(s(p)*(by-cy)+s(q)*(cy-ay)+s(r)*(ay-by))/d,y=(s(p)*(cx-bx)+s(q)*(ax-cx)+s(r)*(bx-ax))/d;return[x,y,Math.hypot(ax-x,ay-y)].map(v=>v.toFixed(4))};
const O1=arc([.375,.15],[.24,.292],[-.006,.337]),O2=arc([.11,.12],[.078,.235],[-.006,.337]);
const ROCKET=`#version 300 es
precision highp float;in vec2 q;out vec4 o;uniform sampler2D art;uniform vec3 T,B,N,C;uniform vec2 qc,qs;uniform float Lu,K,fl,px,tm,ic;
float prof(float x){float t=clamp(x,0.,1.);return t<.45?mix(.088,.178,sin(clamp((t-.03)/.42,0.,1.)*1.5708)):.178*pow(max(0.,1.-pow((t-.45)/.55,2.)),.93)-.007*smoothstep(.692,.700,t)*(1.-smoothstep(.8,.95,t));}
vec2 un(vec2 a,vec2 b){return a.x<b.x?a:b;}
float bell(float x){return .060+.030*pow(clamp((.085-x)/.1,0.,1.),1.4);}
// what each part is: 1 paint, 2 red metal, 3 glass, 4 bright metal, 5 inside of the engine
vec2 sdf(vec3 p){float r=length(p.yz);float g=.0028*exp(-pow((p.x-.697)/.0045,2.))+.0016*exp(-pow((p.x-.235)/.003,2.));float b=max((r-prof(p.x)+g)*.62,.062-p.x);if(p.x>1.)b=length(vec3(p.x-1.,p.yz));vec2 d=vec2(b,p.x>.697?2.:p.x<.0655?4.:1.);
float w=abs(r-bell(p.x))-.0055;w=max(w,abs(p.x-.036)-.048);d=un(d,vec2(w*.85-.001,r<bell(p.x)?5.:4.));d=un(d,vec2(max(r-.070,abs(p.x-.066)-.012),5.));
d=un(d,vec2(length(vec2(r-.094,p.x-.064))-.011,4.));
float s=1.5708,a=atan(p.z,p.y);a=mod(a+s*.5,s)-s*.5;vec2 e=vec2(p.x,r*cos(a));float h=r*sin(a);float f=max(length(e-vec2(${O1[0]},${O1[1]}))-${O1[2]},${O2[2]}-length(e-vec2(${O2[0]},${O2[1]})));f=max(max(f,.06-e.y),max(-e.x-.02,e.x-.38));
float th=.0115-.020*max(0.,e.y-.13);vec2 c=vec2(f+.008,abs(h)-th+.006);d=un(d,vec2((min(max(c.x,c.y),0.)+length(max(c,0.))-.007)*.8,2.));
vec3 k=vec3(p.x-.4985,p.y-.002,abs(p.z)-.173);float kr=length(k.xy);d=un(d,vec2(length(vec2(kr-.083,k.z))-.0165,4.));d=un(d,vec2((length(vec3(k.xy,k.z*1.7))-.08)*.58,3.));return d;}
vec3 nor(vec3 p,float e){vec2 h=vec2(e,0);return normalize(vec3(sdf(p+h.xyy).x-sdf(p-h.xyy).x,sdf(p+h.yxy).x-sdf(p-h.yxy).x,sdf(p+h.yyx).x-sdf(p-h.yyx).x));}
// a small studio around the rocket: big soft light upper left, cool strip on the right, darker floor
vec3 room(vec3 r,float soft){float up=r.y*.75-r.x*.35+r.z*.25;vec3 c=mix(vec3(.30,.33,.44),vec3(.93,.95,1.),smoothstep(-.75,.75,up));c*=1.-.55*smoothstep(.55,.0,abs(up+.18))*(1.-soft);
float k=dot(r,normalize(vec3(-.50,.72,.50)));c+=vec3(1.,.985,.96)*(smoothstep(.80-soft*.35,.90+soft*.08,k)*(1.1-.6*soft));float e=dot(r,normalize(vec3(.88,.05,.30)));c+=vec3(.62,.78,1.)*smoothstep(.88-soft*.3,.96,e)*(.55-.25*soft);return c;}
vec4 flame(vec3 ro,vec3 rd,float tmax,float jit){if(fl<=0.)return vec4(0);const float L=.62;vec3 c=vec3(-.30,0,0);float tc=dot(c-ro,rd);vec4 a=vec4(0);const int M=34;float t0=max(0.,tc-.55),dt=1.1/float(M);for(int i=0;i<M;i++){float t=t0+(float(i)+jit)*dt;if(t>tmax)break;vec3 p=ro+rd*t;float s=(.012-p.x)/L;if(s<0.||s>1.)continue;
float wob=.010*s*sin(tm*31.+s*19.)+.006*s*sin(tm*53.-s*31.);float r=length(p.yz+vec2(wob,-wob*.7));float R=mix(.050,.100,smoothstep(0.,.36,s))*pow(1.-s,.62)*(.96+.05*sin(tm*47.-s*24.))+.002;float v=r/R;float d=exp(-v*v*1.5)*smoothstep(1.9,1.2,v)*pow(1.-s,.85)*(.35+.65*smoothstep(0.,.13,s));
float core=exp(-v*v*2.6)*(1.-smoothstep(.0,.8,s));vec3 col=mix(vec3(.93,.20,.13),vec3(1.,.50,.16),smoothstep(.95,.15,s+v*.22));col=mix(col,vec3(1.,.93,.72),clamp(core*1.9,0.,1.));float al=1.-exp(-d*dt*15.*fl);a.rgb+=(1.-a.a)*col*al;a.a+=(1.-a.a)*al;}return a;}
vec4 one(vec2 s,float jit){mat3 M=mat3(T,B,N);float z0=C.z+1.35*Lu;if(K>0.)z0=min(z0,.985/K);vec3 ro=(vec3(s*(1.-K*z0),z0)-C)/Lu*M,rd=normalize(vec3(s*K,-1.))*M;vec3 rw=normalize(vec3(s*K,-1.));float t=0.;vec2 d;bool hit=false;for(int i=0;i<190;i++){d=sdf(ro+rd*t);if(d.x<.0003){hit=true;break;}t+=d.x;if(t>3.4)break;}
vec4 fr=flame(ro,rd,hit?t:9.,jit);if(!hit)return fr;vec3 p=ro+rd*t,nl=nor(p,.0012),n=M*nl,r=reflect(rw,n);float m=d.y,fre=pow(1.-max(dot(n,-rw),0.),4.);
float ao=0.;for(int i=1;i<5;i++){float h=.022*float(i);ao+=(h-min(h,sdf(p+nl*h).x*1.25))/h;}ao=clamp(1.-ao*.21,.25,1.);
vec3 key=normalize(vec3(-.50,.72,.50));float dif=max(dot(n,key),0.),wrap=max((dot(n,key)+.45)/1.45,0.),sky=n.y*.5+.5;vec3 col;
if(m<1.5){vec3 b=vec3(.955,.955,.975);col=b*(vec3(.60,.615,.665)+vec3(.12,.12,.11)*sky+vec3(.42,.41,.37)*wrap);col*=mix(vec3(.80,.82,.92),vec3(1.),ao);col=mix(col,room(r,0.),.055+.40*fre);}
else if(m<2.5){vec3 b=vec3(.62,.125,.175);vec3 e=room(r,.75);float l=dot(e,vec3(.33));col=b*(.44+.26*sky+.36*wrap)*mix(.6,1.,ao)+b*pow(l,1.8)*.36+vec3(1.,.62,.66)*pow(max(dot(r,key),0.),14.)*.34;col=mix(col,room(r,.2)*vec3(1.,.70,.74),.05+.32*fre);}
else if(m<3.5){vec3 k=vec3(p.x-.4985,p.y-.002,0.);float rr=length(k.xy)/.08;col=mix(vec3(.06,.30,.86),vec3(.012,.055,.30),smoothstep(.15,1.,rr));col+=vec3(.16,.42,.85)*smoothstep(.8,.0,length(k.xy/.08-vec2(-.10,.30)))*.55;col=mix(col,room(r,0.),.07+.5*fre);}
else if(m<4.5){vec3 e=room(r,.12);col=vec3(.90,.915,.95)*(e*.80+.05)*mix(.55,1.,ao);col+=vec3(1.)*pow(max(dot(r,key),0.),40.)*.4;}
else{float c=smoothstep(-.012,.056,p.x);col=mix(vec3(.10,.10,.13),mix(mix(vec3(.34,.20,.19),vec3(1.,.46,.15),smoothstep(0.,.55,c)),vec3(1.,.96,.84),smoothstep(.5,1.,c)),clamp(fl,0.,1.));}
// warm light from its own flame
if(m<4.5)col+=(m>3.5?.45:1.)*vec3(1.,.40,.13)*fl*(max(-nl.x,0.)*.42+.14)*exp(-max(p.x,0.)*9.)*ao;
return vec4(fr.rgb+(1.-fr.a)*clamp(col,0.,1.),1.);}
void main(){vec2 s=qc+q*qs;vec4 c=vec4(0);for(int i=0;i<4;i++){vec2 j=vec2(float(i&1)-.5,float(i>>1)-.5);j=vec2(j.x*.75+j.y*.35,j.y*.75-j.x*.35)*.72;c+=one(s+j*px,fract(sin(dot(gl_FragCoord.xy+float(i)*7.3,vec2(12.99,78.23)))*43758.5));}c/=4.;
if(ic>0.){vec2 v=(s-C.xy)/Lu;vec2 p=vec2(dot(v,T.xy)/dot(T.xy,T.xy),dot(v,B.xy)/dot(B.xy,B.xy));vec2 uv=vec2(128.+486.*(p.x*.7559-p.y*.6547),330.-486.*(p.x*.6547+p.y*.7559))/vec2(500.,468.);vec4 k=texture(art,uv);if(uv.x<0.||uv.y<0.||uv.x>1.||uv.y>1.)k=vec4(0);c=mix(c,vec4(k.rgb*k.a,k.a),ic);}o=c;}`;
const STRIP=`#version 300 es
precision highp float;in vec4 c;out vec4 o;uniform float hot,fk;
void main(){float v=abs(c.x),age=c.y,al=c.z;float body=smoothstep(1.,.86,v/.62),edge=exp(-pow((v-.50)/.10,2.)),mid=exp(-v*v/.05),glow=exp(-v*v/.22)*(1.-smoothstep(.7,1.,v));
vec3 blue=mix(vec3(.52,.76,.99),vec3(.90,.965,1.),clamp(edge+mid*.5,0.,1.));float a=max(body*(.66+.30*edge+.18*mid),glow*.30);if(v>.5)blue=mix(blue,vec3(.30,.60,.95),smoothstep(.5,.75,v));
float h=clamp(1.-age/hot,0.,1.);float hh=smoothstep(0.,.55,h);float nar=smoothstep(1.,.35,v/(mix(.45,.78,smoothstep(1.,.75,h))*mix(.25+.75*smoothstep(0.,.75,h),1.,al)));vec3 fire=mix(vec3(1.,.34,.34),vec3(1.,.47,.27),smoothstep(.35,.8,h));fire=mix(fire,vec3(1.,.93,.76),smoothstep(.55,1.,h)*exp(-v*v/.07));
float fa=max(nar*(.86+.14*h),glow*.55*al)*hh*fk;fa*=c.w;a*=al;vec3 col=mix(blue,fire,clamp(fa*1.4/max(al,.04),0.,1.));a=max(a,fa);o=vec4(col*a,a);}`;
const GLOBE=`#version 300 es
precision highp float;in vec2 q;out vec4 o;uniform sampler2D art;uniform float y,e;
vec2 uv(vec2 p){return (p*${(321/324.5).toFixed(5)}+1.)*.5;}
vec3 low(vec2 p){p*=.9;vec3 s=vec3(0);for(int i=0;i<8;i++){float a=float(i)*.785;s+=textureLod(art,uv(p*.92+vec2(cos(a),sin(a))*.1),5.).rgb;}return s/8.;}
void main(){vec2 p=q;float r=length(p);float a=clamp((1.-r)/e+.5,0.,1.);if(a<=0.){o=vec4(0);return;}vec3 here=texture(art,uv(p)).rgb;float z=sqrt(max(0.,1.-r*r));vec3 v=vec3(p,z);float c=cos(y),s=sin(y);vec2 w=vec2(v.x*c+v.z*s,v.y);w*=min(1.,.955/max(length(w),.001));
float f=smoothstep(.04,.5,v.z*c-v.x*s);vec3 col=low(p)+(texture(art,uv(w)).rgb-low(w))*f;float k=max(smoothstep(.80,.94,r),1.-smoothstep(0.,.03,abs(y)));col=mix(clamp(col,0.,1.),here,k);o=vec4(col*a,a);}`;
const load=async s=>{const i=new Image;i.src=s;await i.decode();return i};
/** cv: the canvas; unit: canvas pixels per icon unit (the icon is 1024 wide); at: the globe's centre on the canvas; start: where the rocket comes from, in ring half-lengths from the globe */
export const makeFlight=async(cv,{img,unit,at,start})=>{const W=cv.width,H=cv.height,g=document.createElement('canvas'),gl=g.getContext('webgl2',{premultipliedAlpha:true,antialias:true,preserveDrawingBuffer:true,powerPreference:'high-performance'});if(!gl)throw new Error('no WebGL2');
const L=Object.fromEntries(await Promise.all(['tile','globe','trail','rocket','icon'].map(async n=>[n,await load(img+n+'.webp')])));
const k=unit,ox=at[0]-CX*k,oy=at[1]-CY*k;g.width=W;g.height=H;route(way4(start));
const prog=(v,f)=>{const p=gl.createProgram();for(const[t,s]of[[gl.VERTEX_SHADER,v],[gl.FRAGMENT_SHADER,f]]){const o=gl.createShader(t);gl.shaderSource(o,s);gl.compileShader(o);gl.attachShader(p,o)}gl.bindAttribLocation(p,0,'a');gl.bindAttribLocation(p,1,'b');gl.linkProgram(p);return p};
const box='#version 300 es\nin vec4 a;out vec2 q;uniform vec4 r;uniform vec2 v;void main(){q=a.zw;vec2 p=(r.xy+a.xy*r.zw)/v*2.-1.;gl_Position=vec4(p.x,-p.y,0,1);}';
const pr=prog(box,ROCKET),pg=prog(box,GLOBE),ps=prog('#version 300 es\nin vec4 a;in vec2 b;out vec4 c;uniform vec2 v;void main(){c=vec4(b.x,a.z,a.w,b.y);vec2 p=a.xy/v*2.-1.;gl_Position=vec4(p.x,-p.y,0,1);}',STRIP),places=new Map,U=(p,n)=>{const q=p.key+n;let l=places.get(q);if(l===undefined)places.set(q,l=gl.getUniformLocation(p,n));return l};[pr,pg,ps].forEach((p,i)=>p.key=i);
const par=gl.getExtension('KHR_parallel_shader_compile');if(par)while(![pr,pg,ps].every(p=>gl.getProgramParameter(p,par.COMPLETION_STATUS_KHR)))await new Promise(r=>setTimeout(r,16));
for(const p of[pr,pg,ps])if(!gl.getProgramParameter(p,gl.LINK_STATUS))throw new Error(gl.getProgramInfoLog(p)||'shader');
const tx=i=>{const t=gl.createTexture();gl.bindTexture(gl.TEXTURE_2D,t);gl.texImage2D(gl.TEXTURE_2D,0,gl.RGBA,gl.RGBA,gl.UNSIGNED_BYTE,i);gl.generateMipmap(gl.TEXTURE_2D);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_MIN_FILTER,gl.LINEAR_MIPMAP_LINEAR);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_S,gl.CLAMP_TO_EDGE);gl.texParameteri(gl.TEXTURE_2D,gl.TEXTURE_WRAP_T,gl.CLAMP_TO_EDGE);return t},tR=tx(L.rocket),tG=tx(L.globe),buf=gl.createBuffer();gl.enable(gl.BLEND);gl.blendFunc(gl.ONE,gl.ONE_MINUS_SRC_ALPHA);
const begin=p=>{gl.viewport(0,0,W,H);gl.clearColor(0,0,0,0);gl.clear(gl.COLOR_BUFFER_BIT);gl.useProgram(p);gl.uniform2f(U(p,'v'),W,H);gl.bindBuffer(gl.ARRAY_BUFFER,buf);gl.enableVertexAttribArray(0)};
const quad=(p,t,X,Y,w,h,s)=>{begin(p);gl.disableVertexAttribArray(1);gl.bindTexture(gl.TEXTURE_2D,t);gl.uniform4f(U(p,'r'),X,Y,w,h);gl.bufferData(gl.ARRAY_BUFFER,new Float32Array([-1,-1,-s[0],-s[1],1,-1,s[0],-s[1],-1,1,-s[0],s[1],1,1,s[0],s[1]]),gl.STREAM_DRAW);gl.vertexAttribPointer(0,4,gl.FLOAT,false,0,0)};
const X=v=>ox+v*k,Y=v=>oy+v*k;const x=cv.getContext('2d');
const ringAt=e=>{const[u,w]=flat(e),P=turn3(u,w);return[CX+P[0]*EA,CY-P[1]*EA,P[2],1]};
const trail=(d,near,o)=>{strip(d,near,o,0);if(d>215)strip(d,near,o,1)};
const strip=(d,near,{fade=0,fk=1,all=1},shut)=>{if(!shut)begin(ps);else{gl.useProgram(ps);gl.bindBuffer(gl.ARRAY_BUFFER,buf);gl.enableVertexAttribArray(0)}const close=sm((d-215)/45),soft=34-26*sm((d-30)/80),top=shut?JOIN+.4:d,at=shut?ringAt:spot,pts=[],n=shut?60:360,d0=shut?-81.3:Math.max(d-360,START),z1=size(d);let age=0,prev=null;for(let i=0;i<=n;i++){const e=top-(top-d0)*i/n,p=at(e);if(prev)age+=Math.hypot(p[0]-prev[0],p[1]-prev[1]);prev=p;
let al=shut?close:e>=JOIN?1:Math.max(sm((e-JOIN+soft)/soft)*(1-close),.75*Math.exp(-age/(420*TAIL*z1/.36))*sm((e-START)/12)*(1-sm((d-40)/60)));const hotOnly=sm(1-age/(430*TAIL*z1));if(e<CURL)al*=1-fade;al*=(.62+.38*(shut?0:Math.exp(-age/900)))*all;const hot=shut?0:hotOnly*sm((d-JOIN)/70);const q0=at(e-.4),q1=at(e+.4),l=Math.hypot(q1[0]-q0[0],q1[1]-q0[1]),nx=-(q1[1]-q0[1])/l,ny=(q1[0]-q0[0])/l;const w=(26+8*Math.min(p[2],.96))*p[3]*(1+.45*(shut?0:grow(d))*sm(1-age/700));pts.push([X(p[0]),Y(p[1]),nx*w*k,ny*w*k,age,al,p[2],hot])}
const D=[];for(let i=0;i<n;i++){const a=pts[i],b=pts[i+1];if((a[6]+b[6]>=0)!==near)continue;const v=(q,s)=>D.push(q[0]+q[2]*s,q[1]+q[3]*s,q[4],q[5],s,q[7]);v(a,-1);v(a,1);v(b,-1);v(b,-1);v(a,1);v(b,1)}
gl.uniform1f(U(ps,'hot'),420*z1);gl.uniform1f(U(ps,'fk'),fk);gl.bufferData(gl.ARRAY_BUFFER,new Float32Array(D),gl.STREAM_DRAW);gl.enableVertexAttribArray(1);gl.vertexAttribPointer(0,4,gl.FLOAT,false,24,0);gl.vertexAttribPointer(1,2,gl.FLOAT,false,24,16);gl.drawArrays(gl.TRIANGLES,0,D.length/6)};
const rocket=(d,fk,fix,tm=0)=>{const{P,K}=space(d),f=frame(d,!!fix),L=(fix||real(d))*486/EA;let x0=1e9,x1=-1e9,y0=1e9,y1=-1e9;for(let i=0;i<8;i++){const a=i&1?1.06:-.72,b=i&2?.37:-.37,c=i&4?.37:-.37,q=[0,1,2].map(j=>P[j]+(f.T[j]*a+f.B[j]*b+f.N[j]*c)*L),m=1/Math.max(.03,1-K*q[2]);x0=Math.min(x0,q[0]*m);x1=Math.max(x1,q[0]*m);y0=Math.min(y0,q[1]*m);y1=Math.max(y1,q[1]*m)}
const u=EA*k,ex=-(ox+CX*k)/u,ey=(oy+CY*k)/u;x0=Math.max(x0,ex);x1=Math.min(x1,ex+W/u);y1=Math.min(y1,ey);y0=Math.max(y0,ey-H/u);if(x1<=x0||y1<=y0){begin(pr);return}const mx=(x0+x1)/2,my=(y0+y1)/2,hx=(x1-x0)/2,hy=(y1-y0)/2;quad(pr,tR,X(CX+mx*EA),Y(CY-my*EA),hx*u,hy*u,[1,-1]);
const v=(n,...a)=>gl['uniform'+a.length+'f'](U(pr,n),...a);v('T',...f.T);v('B',...f.B);v('N',...f.N);v('C',...P);v('qc',mx,my);v('qs',hx,hy);v('Lu',L);v('K',K);v('fl',fk*(1-grow(d)));v('px',1/u);v('tm',tm);v('ic',fix?0:sm((d-271)/6.5));gl.drawArrays(gl.TRIANGLE_STRIP,0,4)};
const globe=y=>{quad(pg,tG,X(CX),Y(CY),324.5*k,324.5*k,[324.5/321,324.5/321]);gl.uniform1f(U(pg,'y'),y);gl.uniform1f(U(pg,'e'),2/(321*k));gl.drawArrays(gl.TRIANGLE_STRIP,0,4)};
const put=(a=1)=>{if(a<=0)return;x.globalAlpha=a;x.drawImage(g,0,0);x.globalAlpha=1},pic=(i,X0,Y0,a=1,w=i.width,h=i.height)=>{if(a<=0)return;x.globalAlpha=a;x.drawImage(i,X(X0),Y(Y0),w*k,h*k);x.globalAlpha=1};x.imageSmoothingQuality='high';
// d: where on the path; end: 0..1 once it has landed
const draw=(d,{end=0,time=0,plain=false,turn=null}={})=>{x.clearRect(0,0,W,H);const front=spot(d)[2]>=0,fk=(.94+.04*Math.sin(time*37)+.03*Math.sin(time*61+1)),show=1,ti=sm(end/.7),art=sm((end-.25)/.75);
if(ti&&!plain){const s=.94+.06*ti;x.save();x.translate(X(518),Y(514));x.scale(s,s);x.translate(-X(518),-Y(514));pic(L.tile,88,84,ti);x.restore()}
const o={fade:sm(end/.8),fk};trail(d,false,o);put();if(!front){rocket(d,fk,0,time);put(show)}
globe(turn===null?0:-.34*Math.pow(1-cl(turn/LAND),1.6));put();
x.save();x.beginPath();x.arc(X(CX),Y(CY),321*k,0,7);x.clip();trail(d,false,o);put(.26*(1-o.fade));if(!front){rocket(d,fk,0,time);put(.32)}x.restore();
trail(d,true,{...o,all:1-sm((art-.4)/.6)});put();pic(L.trail,128,560,art);if(front){rocket(d,fk,0,time);put(art>=1?0:show)}pic(L.rocket,524,228,art);if(!plain&&end>.5){const v=end>.9999?1:sm((end-.5)/.5);x.save();x.globalCompositeOperation='destination-out';x.globalAlpha=v;x.fillRect(0,0,W,H);x.restore();x.globalCompositeOperation='lighter';pic(L.icon,0,0,v);x.globalCompositeOperation='source-over'}};
return{secs:LONG,at:t=>draw(when(Math.min(t-LEAD,FLY)),{end:cl((t-LAND)/SETTLE),time:t,turn:t}),free:()=>gl.getExtension('WEBGL_lose_context')?.loseContext()}};
