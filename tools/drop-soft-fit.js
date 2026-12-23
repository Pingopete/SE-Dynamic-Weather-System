// Rain drops in maps from a third of today's size down (Shaped.Soft in DropSim.Size.cs, WS_SOFT_PIXEL in Shaders/Overlay.hlsli), by themselves: node drop-soft-fit.js
// First, how a drop of a size (half-width R and height H, in the small map's own pixels) comes out read straight and read softly: its extent, its slope, how often it is seen at all, and
// how much extent and slope change as it slides from pixel to pixel (the +/-: what blinks). Second, how large a share of the drops may be drawn at the least size that holds still for
// as much of the glass to be under water as at full: over q squared, q the true half-width in pixels. (DropSim.Size.cs has a little more than that, for the drops lie flatter.)
const ss=(a,b,x)=>{x=Math.min(1,Math.max(0,(x-a)/(b-a)));return x*x*(3-2*x)};
// quadratic B-spline reader / bilinear. coordinates in texels
function reader(m,n,soft){const g=(x,y)=>x<0||y<0||x>=n||y>=n?0:m[x+y*n];
 if(!soft)return(x,y)=>{x-=.5;y-=.5;const i=Math.floor(x),j=Math.floor(y);x-=i;y-=j;return (g(i,j)*(1-x)+g(i+1,j)*x)*(1-y)+(g(i,j+1)*(1-x)+g(i+1,j+1)*x)*y};
 return(x,y)=>{const i=Math.floor(x),j=Math.floor(y);const fx=x-i,fy=y-j;const w=f=>[.5*(1-f)*(1-f),.75-(f-.5)*(f-.5),.5*f*f];const a=w(fx),b=w(fy);let s=0;for(let k=0;k<3;k++)for(let l=0;l<3;l++)s+=a[k]*b[l]*g(i+k-1,j+l-1);return s}}
// drop of half-width R (texels), height H; returns area(texel²), slope sum (height per texel), chance, spread of area
function drop(R,H,soft,step=1,N=24){let As=[],Ls=[],P=0,seed=7;const rnd=()=>{seed=(seed*16807)%2147483647;return seed/2147483647};const G=Math.ceil(R)+3,n=2*G,st=.1;
 for(let k=0;k<N;k++){const ox=G+rnd(),oy=G+rnd(),m=new Float64Array(n*n);let A=0,L=0,mx=0;for(let y=0;y<n;y++)for(let x=0;x<n;x++){const dx=x+.5-ox,dy=y+.5-oy;m[x+y*n]=Math.round(255*H*Math.max(0,1-(dx*dx+dy*dy)/(R*R)))/255}
 const at=reader(m,n,soft);for(let y=st/2;y<n;y+=st)for(let x=st/2;x<n;x+=st){const h=at(x,y),w=ss(.02,.07,h);if(w>0){A+=w;L+=w*Math.hypot(at(x+step,y)-h,at(x,y+step)-h)/step;mx=Math.max(mx,w)}}As.push(A*st*st);Ls.push(L*st*st);P+=mx>.5}
 const M=a=>a.reduce((p,q)=>p+q,0)/N,sd=a=>{const m=M(a);return Math.sqrt(M(a.map(v=>(v-m)**2)))/m};return{A:M(As),L:M(Ls),P:P/N,sA:sd(As),sL:sd(Ls)}}
module.exports={drop,reader,ss};
if(require.main===module){const f=v=>v.toFixed(2);
for(const soft of [false,true])for(const R of [.58,.7,.85,1,1.2,1.5,2])console.log(soft?'soft':'lin ','R',R,[.15,.25,.4,.6,.8,1].map(H=>{const d=drop(R,H,soft,soft?.5:1);return `H${H}: A${f(d.A)} L/A${f(d.L/d.A)} P${f(d.P)} ±${f(d.sA)}/${f(d.sL)}`}).join(' | '))
const mm=.7314;for(const s of [3,4,6,8])for(const size of [.617,1])console.log('pixels '+s+' times as wide, drops of '+size+': '+[1.1,1.8,2.4,3.2,4.4,5.4].map(r=>{const R=r*size*mm,H=Math.min(1,r/8),q=R/s,f=drop(R,H,false,1,12),d=drop(Math.max(q-.25,1),Math.min(1,Math.max(H*1.3,.55)),true,.5,12);
 return `q ${q.toFixed(2)} share ${(f.A/s/s/d.A).toFixed(3)} (${(f.A/s/s/d.A/q/q).toFixed(2)} q^2) slope ${((d.L/d.A/s)/(f.L/f.A)).toFixed(2)}`}).join(' | '))}
