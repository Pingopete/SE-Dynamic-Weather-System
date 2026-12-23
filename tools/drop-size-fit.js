// all in units of today's texel (F=1). drops: height profile. q = R in today's texels.
const ss=(a,b,x)=>{x=Math.min(1,Math.max(0,(x-a)/(b-a)));return x*x*(3-2*x)};
function reader(m,n,t){return (x,y)=>{x=x/t-.5;y=y/t-.5;const ix=Math.floor(x),iy=Math.floor(y);if(ix<0||iy<0||ix>=n-1||iy>=n-1)return 0;x-=ix;y-=iy;const o=ix+iy*n;return (m[o]*(1-x)+m[o+1]*x)*(1-y)+(m[o+n]*(1-x)+m[o+n+1]*x)*y}}
function drop(R,H,t,R2,H2,N=40){const st=.2;let A=0,L=0,P=0,seed=7;const rnd=()=>{seed=(seed*16807)%2147483647;return seed/2147483647};
 const G=Math.ceil(Math.max(R,R2)/t)+3,n=2*G;H2=Math.min(1,H2);
 for(let k=0;k<N;k++){const ox=(G+rnd())*t,oy=(G+rnd())*t,m=new Float64Array(n*n);
  for(let y=0;y<n;y++)for(let x=0;x<n;x++){const dx=(x+.5)*t-ox,dy=(y+.5)*t-oy;m[x+y*n]=Math.round(255*H2*Math.max(0,1-(dx*dx+dy*dy)/(R2*R2)))/255}
  const at=reader(m,n,t);let mx=0;for(let y=st/2;y<n*t;y+=st)for(let x=st/2;x<n*t;x+=st){const h=at(x,y),w=ss(.02,.07,h);if(w>0){A+=w;L+=w*Math.hypot(at(x+t,y)-h,at(x,y+t)-h)/t;mx=Math.max(mx,w)}}P+=mx>.5}
 return [A*st*st/N,L*st*st/N,P/N]}
function line(W,T,t,W2,T2,g0,N=40){const st=.2,G=8,n=2*G+4;let A=0,L=0,S=0,c=0,seed=7;const rnd=()=>{seed=(seed*16807)%2147483647;return seed/2147483647};T2=Math.min(1,T2);
 for(let k=0;k<N;k++){const an=rnd()*Math.PI,ca=Math.cos(an),sa=Math.sin(an),off=rnd()*t,m=new Float64Array(n*n),C=n*t/2;
  for(let y=0;y<n;y++)for(let x=0;x<n;x++){const d=((x+.5)*t-C)*ca+((y+.5)*t-C)*sa-off;m[x+y*n]=Math.round(255*T2*Math.max(0,1-d*d/(W2*W2)))/255}
  const at=reader(m,n,t);for(let l=-5;l<5;l+=.5){let best=0;for(let d=-6;d<6;d+=st){const x=C+(d+off)*ca-l*sa,y=C+(d+off)*sa+l*ca,h=at(x,y),w=ss(g0,g0+.05,h);A+=w;best=Math.max(best,w);L+=w*Math.hypot(at(x+t,y)-h,at(x,y+t)-h)/t}S+=best;c++}}
 return [A*st/c,L*st/c,S/c]}
module.exports={drop,line};
if(require.main===module){const f=x=>x.map(v=>v.toFixed(3)).join(' ');
const mm=.7314; // today's texels in a mm (level 1)
if(process.argv[2]!='line')for(const s of [1.2,1.5,2]) for(const [size,r] of [[.617,1.1],[.617,1.4],[.617,1.8],[.617,2.4],[.617,3.2],[.617,4.4],[.617,5.4],[1,1.1],[1,1.8],[1,3.2],[1,5.4]]){
 const R=r*size*mm,H=r/8,full=drop(R,H,1,R,H);let b=null;
 const e=(q)=>Math.abs(Math.log((q[0]+.02)/(full[0]+.02)))+Math.abs(Math.log((q[1]+.003)/(full[1]+.003)))+Math.abs(q[2]-full[2]);
 for(let R2=Math.max(.5*s,R*.7);R2<Math.max(R*1.15,.8*s);R2+=.05*s)for(let g=.7;g<2.5;g+=.1){const q=drop(R,H,s,R2,H*g,20),v=e(q);if(!b||v<b.v)b={v,R2,g,q}}
 console.log('s',s,'size',size,'r',r,'q=R/t',(R/s).toFixed(2),'R2/t',(b.R2/s).toFixed(2),'shrink',((R-b.R2)/s).toFixed(2),'g',b.g.toFixed(1),' full',f(full),' plain',f(drop(R,H,s,R,H)),' fit',f(b.q))}
else for(const s of [1.2,1.5,2]) for(const [size,r] of [[.617,2],[.617,3],[.617,4],[.617,5.4],[1,3],[1,5.4]]) for(const g0 of [.05,.1]){
 const W=.42*r*size*mm,T=.6*r/8,full=line(W,T,1,W,T,g0);let b=null;const e=q=>Math.abs(q[0]-full[0])/(full[0]+.05)+Math.abs(q[1]-full[1])/(full[1]+.005)+Math.abs(q[2]-full[2]);
 for(let W2=.5*s;W2<1.4*s;W2+=.05*s)for(let g=.5;g<2.6;g+=.1){const q=line(W,T,s,W2,T*g,g0,16),v=e(q);if(!b||v<b.v)b={v,W2,g,q}}
 console.log('s',s,'size',size,'r',r,'g0',g0,'W/t',(W/s).toFixed(2),'W2/t',(b.W2/s).toFixed(2),'g',b.g.toFixed(1),' full',f(full),' plain',f(line(W,T,s,W,T,g0)),' fit',f(b.q))}
}
