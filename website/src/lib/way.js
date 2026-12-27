// Picks the rocket's way in for a screen: one long curve, bending one way only, that runs into the ring.
// It starts from curves worked out beforehand (T) and polishes the best one for this exact start (about 30 ms).
const RD=Math.PI/180,A=39*RD,RAT=.38/1.39,DEEP=Math.sqrt(1-RAT*RAT),cA=Math.cos(A),sA=Math.sin(A);
const t3=(u,w)=>[u*cA-w*RAT*sA,u*sA+w*RAT*cA,-w*DEEP];const cl=(v,a=0,b=1)=>Math.max(a,Math.min(b,v)),sm5=v=>(v=cl(v),v*v*v*(v*(v*6-15)+10));

let SX=0,SY=0,seed=7;const R=()=>(seed=seed*16807%2147483647)/2147483647;
// how good a curve is: no bending back, no sharp turns, steady growth
function ev(p){const[J,CAM,m0,ha,vz,sp,TAU,REL]=p,c=Math.cos(J*RD),s=Math.sin(J*RD),E=t3(c,s),V=t3(-s,c),S=[SX/m0,SY/m0,CAM*(1-1/m0)];
const w=[Math.cos(ha*RD)*Math.cos(vz*RD),Math.sin(ha*RD)*Math.cos(vz*RD),Math.sin(vz*RD)].map(v=>v*sp);
const W=[0,1,2].map(i=>{const v0=w[i]*TAU,v1=V[i]*TAU,a=-E[i]*TAU*TAU,D=E[i]-S[i];return[S[i],v0,0,10*D-6*v0-4*v1+a/2,-15*D+8*v0+7*v1-a,6*D-3*v0-3*v1+a/2]});
let sc=0,pp,ph,pT,ps,len=0,back=0,maxk=0,maxz=0,maxt=0,rev=0,peak=0,smin=9,smax=0,vv,dv=0;const N=90;
for(let i=0;i<=N+18;i++){const q=i/N;let P,Q,K=0;if(q<=1){P=W.map(c=>((((c[5]*q+c[4])*q+c[3])*q+c[2])*q+c[1])*q+c[0]);Q=W.map(c=>(((5*c[5]*q+4*c[4])*q+3*c[3])*q+2*c[2])*q+c[1]);K=(1-sm5((q-REL)/(1-REL)))/CAM}else{const d=J+(q-1)*TAU/RD;P=t3(Math.cos(d*RD),Math.sin(d*RD));Q=t3(-Math.sin(d*RD),Math.cos(d*RD)).map(v=>v*TAU)}
const m=1/Math.max(.02,1-K*P[2]),X=P[0]*m,Y=P[1]*m,l=Math.hypot(...Q),T=Q.map(v=>v/l),size=.345*(1+.16*cl(P[2],-1,.96))*m;
if(pp){const dx=X-pp[0],dy=Y-pp[1],L=Math.hypot(dx,dy),h=Math.atan2(dy,dx);if(ph!==undefined){let e=h-ph;e-=2*Math.PI*Math.round(e/2/Math.PI);if(e<-.0005)back-=e;if(q<=1)maxk=Math.max(maxk,e/L)}ph=h;len+=L;const t=Math.acos(cl(T[0]*pT[0]+T[1]*pT[1]+T[2]*pT[2],-1,1))/RD;if(q<=1)maxt=Math.max(maxt,t);if(vv&&q<=1)dv=Math.max(dv,Math.abs(L/vv-1));vv=L;if(q<=.6&&size<ps)rev+=ps-size}
if(q<=.85)maxz=Math.max(maxz,Math.abs(T[2]));if(q<=1){smax=Math.max(smax,size)}pp=[X,Y];pT=T;ps=size;}
sc=back*400+maxk*2.2+Math.max(0,maxz-.45)*8+maxt*.35+rev*40+Math.max(0,smax-.55)*20+dv*1.2+Math.max(0,.45-maxk)*0;return isFinite(sc)?sc:1e9}

const lo=[-45,1.2,.28,20,-10,.4,.8,0],hi=[5,4,.42,60,40,5,8,.6];
const T=[[-2.16,-.94,-23.126,1.893,.42,60,31.686,5,1.582,.313],[-2.5,-2.42,-45,1.923,0.42,43.799,26.675,5,3.557,0.348],[-3,-2.42,-44.121,2.366,0.42,49.845,28.089,4.976,3.225,0.355],[-3.5,-2.42,-36.083,2.306,0.42,54.668,26.58,5,3.059,0.369],[-4,-2.42,-32.595,2.659,0.42,58.049,26.744,5,2.444,0.455],[-4.6,-2.42,-28.695,3.204,0.42,60,26.718,4.972,2.189,0.494],[-5.4,-2.42,-24.522,3.277,0.42,60,22.613,4.469,1.599,0.598],[-6.4,-2.42,-22.577,2.966,0.42,60,13.302,4.049,0.995,0.6],[-7.8,-2.42,-20.159,2.645,0.42,59.941,7.909,3.885,0.888,0.6]];
export const way4=([x,y])=>{SX=x;SY=y;seed=7;let b,f=Infinity;for(const t of T){const g=ev(t.slice(2));if(g<f){f=g;b=t.slice(2)}}const n=600;for(let i=0;i<n;i++){const w=.12*Math.pow(.01,i/n)+.0005,c=b.map((v,j)=>cl(v+(R()<.45?(R()-.5)*(hi[j]-lo[j])*w:0),lo[j],hi[j])),g=ev(c);if(g<f){b=c;f=g}}return[x,y,...b]};
