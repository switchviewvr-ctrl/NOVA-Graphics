struct Lamp {float4 pos,col,dir;};
cbuffer Params:register(b0){
 float4x4 vp,ivp,oldVP;
 float4 eye, dims, opt;
 Lamp lights[8];
 float4 controls; // occlusion, color transfer, reflection, ambient compensation
 float4 effects;
 float4 reflectionDims; // xy resolution, z first live triangle

}
struct Tri{float3 a,b,c,color;};
RaytracingAccelerationStructure scene:register(t0);
StructuredBuffer<Tri> tris:register(t1);
Texture2D<float4> image:register(t2);
RWTexture2D<float> depth:register(u11);
RWTexture2D<float4> gi:register(u0);
RWTexture2D<float4> dst:register(u1);
RWTexture2D<float4> past:register(u2);
RWTexture2D<float4> filtered:register(u3);
RWStructuredBuffer<float4> weights:register(u4);
RWStructuredBuffer<int> grad:register(u5);
RWTexture2D<float4> surface:register(u12);
RWTexture2D<float4> lastSurface:register(u13);
RWTexture2D<float4> resultSurface:register(u14);
static uint seed;
uint hash(uint x){x^=x>>16;x*=0x7feb352d;x^=x>>15;x*=0x846ca68b;x^=x>>16;return x;}
float rnd(){seed=hash(seed+341);return (seed>>8)*(1./16777216.);}
float3 world(int2 px){
 px=clamp(px,0,int2(dims.xy)-1);
 float2 uv=(px+.5)/dims.xy;
 float4 p=mul(ivp,float4(uv*float2(2,-2)+float2(-1,1),depth[px],1));
 return p.xyz/max(p.w,.00001);
}
float3 deriv(float3 p,int2 px,int2 d){
 float3 a=world(px+d)-p,b=p-world(px-d);return dot(a,a)<dot(b,b)?a:b;
}
float3 direct(float3 p,float3 n,float3 albedo){
 float3 l=0;
 for(int k=0;k<int(opt.y);k++){
  Lamp a=lights[k];float3 v=a.pos.xyz-p;
  float r=a.pos.w<0?50:length(v);
  v=a.pos.w<0?-a.dir.xyz:v/max(.001,r);
  float att=a.pos.w<0?1:saturate(1-r/a.pos.w)/(1+r*r);
  if(a.dir.w>-.99)att*=smoothstep(a.dir.w,lerp(a.dir.w,1,.42),dot(-v,a.dir.xyz));
  float f=att*saturate(dot(n,v));
  if(f<.001||r<.012)continue;
  RayDesc s={p+n*.003,.002,v,r-.004};
  RayQuery<RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH|RAY_FLAG_FORCE_OPAQUE> q;
  q.TraceRayInline(scene,0,255,s);while(q.Proceed()){}
  if(q.CommittedStatus()==COMMITTED_NOTHING)l+=a.col.rgb*f;
 }
 return albedo*(.025+l);
}
float lumin(float3 c){return dot(c,float3(.2126,.7152,.0722));}
// Gloss is stored in the integer part of the red channel, in steps of two.
float3 tint(Tri t){return float3(frac(t.color.r*.5)*2,abs(t.color.gb));}
float3 hitColor(Tri t,float3 pos){
 float3 base=tint(t);
 float4 clip=mul(vp,float4(pos,1));
 if(clip.w<=0)return base;
 float2 uv=clip.xy/clip.w*float2(.5,-.5)+.5;
 if(any(uv<=0)||any(uv>=1))return base;
 int2 at=int2(uv*dims.xy);
 if(length(world(at)-pos)>.012+.002*clip.w)return base;
 float3 c=max(image[at].rgb,0);
 return lerp(base,clamp(c*(max(.12,lumin(base))/max(.05,lumin(c))),.012,.95),.72);
}
// Sample a finite emitter for shadows and integrate single scattering along the view ray.
bool clearPath(float3 p,float3 d,float r){
 RayDesc ray={p,.003,d,max(.004,r-.005)};
 RayQuery<RAY_FLAG_FORCE_OPAQUE|RAY_FLAG_ACCEPT_FIRST_HIT_AND_END_SEARCH> q;
 q.TraceRayInline(scene,0,255,ray);while(q.Proceed()){}
 return q.CommittedStatus()==COMMITTED_NOTHING;
}
float3 lampAt(Lamp l,float3 p,out float3 d,out float r){
 float3 v=l.pos.xyz-p;
 r=l.pos.w<0?40:length(v);
 d=l.pos.w<0?-l.dir.xyz:v/max(.0001,r);
 float a=l.pos.w<0?1:saturate(1-r/max(.01,l.pos.w))/(1+r*r);
 if(l.dir.w>-.99)a*=smoothstep(l.dir.w,min(1,l.dir.w+.08),dot(-d,l.dir.xyz));
 return a*l.col.rgb;
}
float4 extraLight(float3 p,float3 n){
 float blocked=0,total=.02;
 [loop]for(int k=0;k<int(opt.y);k++){
  Lamp l=lights[k];float r;float3 d;
  if(effects.x>0){
   float power=lumin(lampAt(l,p,d,r))*saturate(dot(n,d));
   if(power>.001){
    float3 jitter=float3(rnd(),rnd(),rnd())-.5;
    float3 wi=normalize(d+jitter*(l.pos.w<0?.035:.14/max(.2,r)));
    total+=power;
    if(!clearPath(p+n*.005,wi,r))blocked+=power*smoothstep(.025,.20,dot(n,d));
   }
  }
 }
 return float4(float3(0,0,0),.78*effects.x*blocked/total);
}
// Live depth only. The acceleration structure holds the pose at scan time.
// Use fixed sample locations so animated contacts need no temporal accumulation.
float liveContact(int2 px){
 if(controls.x<=0 || depth[px]<=0)return 0;
 float3 p=world(px),v=eye.xyz-p;
 float z=length(v);
 if(z<.01 || z>40)return 0;
 float3 dx=deriv(p,px,int2(1,0)),dy=deriv(p,px,int2(0,1));
 float3 n=cross(dx,dy);
 if(dot(n,n)<1e-18)return 0;
 n=normalize(n);
 if(dot(n,v)<0)n=-n;
 float radius=clamp(.14/max(.0001,min(length(dx),length(dy))),4,96);
 float sum=0;
 [loop]for(int k=0;k<8;k++){
  float angle=k*.7853981634;
  float2 dir=float2(cos(angle),sin(angle));
  float horizon=0;
  [loop]for(int i=1;i<=5;i++){
   int2 q=px+int2(round(dir*(1+radius*(i*i*.04))));
   if(any(q<0)||any(q>=int2(dims.xy)))break;
   if(depth[q]<=0)continue;
   float3 d=world(q)-p;
   float dist=length(d);
   float h=saturate((dot(n,d)-.0015)/max(.001,dist)-.08);
   horizon=max(horizon,h*(1-smoothstep(.02,.16,dist)));
  }
  sum+=horizon;
 }
 return min(.58,sum*.125)*controls.x;
}
float4 surfaceLight(float3 p,float3 n,float3 v,bool high){
 float3 spec=0;
 if(controls.z>0&&(high||reflectionDims.x==0)){
  float3 x=normalize(cross(abs(n.y)<.98?float3(0,1,0):float3(0,0,1),n)),y=cross(n,x);
  RayDesc probe={p+v*.012,.0001,-v,.024};
  RayQuery<RAY_FLAG_FORCE_OPAQUE> a;a.TraceRayInline(scene,0,255,probe);while(a.Proceed()){}
  if(a.CommittedStatus()==COMMITTED_TRIANGLE_HIT){
   float gloss=floor(tris[a.CommittedPrimitiveIndex()].color.r*.5)/64;
   if(gloss>.12){
    float angle=rnd()*6.2831853;
    float3 h=normalize(n+(x*cos(angle)+y*sin(angle))*sqrt(rnd())*.22*(1-gloss)*(1-gloss));
    float3 d=reflect(-v,high?n:h);
    if(dot(d,n)>.001){
     RayDesc r={p+n*.004,.004,d,24};
     RayQuery<RAY_FLAG_FORCE_OPAQUE> q;q.TraceRayInline(scene,0,255,r);while(q.Proceed()){}
     if(q.CommittedStatus()==COMMITTED_TRIANGLE_HIT){
      Tri t=tris[q.CommittedPrimitiveIndex()];float3 pos=r.Origin+d*q.CommittedRayT();
      float3 face=normalize(cross(t.b-t.a,t.c-t.a));if(dot(face,d)>0)face=-face;
      float4 clip=mul(vp,float4(pos,1));float2 uv=clip.xy/max(.0001,clip.w)*float2(.5,-.5)+.5;
      int2 at=clamp(int2(uv*dims.xy),0,int2(dims.xy)-1);
      bool visible=clip.w>0&&all(uv>0)&&all(uv<1)&&depth[at]>0;
      if(q.CommittedPrimitiveIndex()>=uint(reflectionDims.z)||t.color.g<0){
       // Live meshes do not carry the full outfit, hair or material set.
       // Never reconstruct hidden characters from the proxy geometry.
       if(visible){
        float error=abs(length(world(at)-eye.xyz)-length(pos-eye.xyz));
        float tolerance=clamp(.0015*clip.w,.002,.006);
        float confidence=1-smoothstep(tolerance*.4,tolerance,error);
        confidence*=smoothstep(0,.01,min(min(uv.x,1-uv.x),min(uv.y,1-uv.y)));
        spec=image[at].rgb*confidence;
       }
      }else if(visible&&length(world(at)-pos)<.015+.002*clip.w)spec=image[at].rgb;
      else spec=direct(pos,face,tint(t));
      spec=clamp(spec,0,3)*gloss*(.13+.65*pow(1-saturate(dot(n,v)),5));
     }
    }
   }
  }
 }
 float4 add=0;
 if(!high&&effects.x>0)add=extraLight(p,n);
 return float4(spec*controls.z+add.rgb,add.w);
}
// Eight fixed nonlinear hidden units plus a learned softmax layer.
// Predict probability mass over four equal cosine-measure azimuth sectors.
float feature(uint i,float3 p,float3 n){
 if(i==0)return 1;
 float a=i*2.39996;float3 w=float3(cos(a),sin(a*1.7),sin(a));
 return tanh(dot(n,w)*1.6+dot(p-eye.xyz,w.zxy)*.52);
}
[numthreads(8,1,1)]
void learn(uint ix:SV_DispatchThreadID){
 float4 g=float4(grad[4*ix],grad[4*ix+1],grad[4*ix+2],grad[4*ix+3]);
 weights[ix]=opt.z==0?0:clamp(weights[ix]*.995+g*(.95/(256*dims.z*dims.w)),-2,2);
 [unroll]for(int k=0;k<4;k++)grad[4*ix+k]=0;
}
[numthreads(8,8,1)]
void trace(uint2 id:SV_DispatchThreadID){
 uint2 sz=dims.zw;
 if(any(id>=sz))return;
 seed=hash(id.y*sz.x+id.x+uint(opt.z)*977811);
 float2 offset=.5;
 int2 px=min(int2(dims.xy)-1,int2((id+offset)*dims.xy/sz));
 float3 p=world(px),v=eye.xyz-p;
 float dist=length(v);v/=max(dist,.0001);
 float3 norm=cross(deriv(p,px,int2(1,0)),deriv(p,px,int2(0,1)));
 float3 n=dot(norm,norm)>1e-18?normalize(norm):v;
 if(dot(n,v)<0)n=-n;
 float3 albedo=clamp(.12+.6*sqrt(max(image[px].rgb,0)),.12,.8);
 float3 L=0,T=1;
 float3 p0=p,n0=n;float4 prob=.25,chosen=0;float compensation=1;
 bool valid=depth[px]>.0000001&&dist<40&&dist>.01;
 surface[id]=valid?surfaceLight(p,n,v,false):float4(0,0,0,0);
 [loop]for(uint bounce=0;valid&&opt.x>0&&bounce<5;bounce++){
 if(bounce>0)L+=T*direct(p,n,albedo);
 if(bounce==4)break;
 float phi=rnd();
 if(bounce==0){
  float4 logits=0;
  [unroll]for(uint i=0;i<8;i++)logits+=weights[i]*feature(i,p,n);
  float4 scores=exp(clamp(logits,-6,6));prob=scores/dot(scores,1.0.xxxx);
  float4 mixp=.5*prob+.125;
  uint k=(phi<mixp.x)?0:((phi<mixp.x+mixp.y)?1:((phi<1-mixp.w)?2:3));
  chosen[k]=1;compensation=.25/mixp[k];phi=(k+rnd())*.25;
  T*=compensation;
 }
 phi*=6.2831853;
 float u=rnd();float3 x=normalize(cross(abs(n.y)<.98?float3(0,1,0):float3(0,0,1),n));
 float3 d=n*sqrt(1-u)+sqrt(u)*(x*cos(phi)+cross(n,x)*sin(phi));
 T*=albedo;
 RayDesc ray={p+n*.004,.002,d,30};
 RayQuery<RAY_FLAG_FORCE_OPAQUE> hit;hit.TraceRayInline(scene,0,255,ray);while(hit.Proceed()){}
 if(hit.CommittedStatus()==COMMITTED_NOTHING){
  L+=T*float3(.055,.067,.088);
  break;
 }
 Tri tri=tris[hit.CommittedPrimitiveIndex()];
 dist=hit.CommittedRayT();p=ray.Origin+dist*d;v=-d;
 float3 face=cross(tri.b-tri.a,tri.c-tri.a);
 n=normalize(face);if(dot(n,v)<0)n=-n;
 albedo=hitColor(tri,p);
 albedo=clamp(lerp(lumin(albedo).xxx,albedo,controls.y),0,.96);
 }
 if(valid&&opt.x>0){
 float4 err=clamp(dot(L,float3(.21,.72,.07))*6,0,4)*(chosen-prob);
 [unroll]for(uint i=0;i<8;i++){
  int4 g=round(256*err*feature(i,p0,n0));
  [unroll]for(int k=0;k<4;k++)InterlockedAdd(grad[4*i+k],g[k]);
 }}
 gi[id]=float4(L,liveContact(int2((id+.5)*dims.xy/dims.zw)));
}
[numthreads(8,8,1)]
void smoothGI(uint2 id:SV_DispatchThreadID){
 if(any(id>=uint2(dims.zw)))return;
 int2 px=int2((id+.5)*dims.xy/dims.zw);
 float3 p=world(px);float z=length(p-eye.xyz);
 float4 prev=mul(oldVP,float4(p,1));
 float2 uv=prev.xy/max(.001,prev.w)*float2(.5,-.5)+.5;
 float4 old=past[clamp(int2(uv*dims.zw),0,int2(dims.zw)-1)];
 float3 peakSpec=0;float3 val=0;float4 fx=0;float total=0;
 for(int y=-1;y<=1;y++)for(int x=-1;x<=1;x++){
  int2 j=clamp(int2(id)+int2(x,y),0,int2(dims.zw)-1);
  float dz=length(world(int2((j+.5)*dims.xy/dims.zw))-eye.xyz)-z;
  float w=exp(-abs(dz)/clamp(.009*z,.005,.028));
  float3 a=gi[j].rgb;
  float4 f=surface[j];if(!all(isfinite(f)))f=0;fx+=w*f;peakSpec=max(peakSpec,w*f.rgb);
  val+=w*(all(isfinite(a))?clamp(a,0,2):0);total+=w;
 }
 val/=max(total,.001);fx/=max(total,.001);
 if(opt.z>0&&prev.w>0&&all(uv>0)&&all(uv<1)&&abs(old.w-z)<min(.012,.006*z)){
  float4 hist=lastSurface[int2(uv*dims.zw)];
  if(all(isfinite(hist))){
   // Do not carry a vanished reflector across a stationary receiver.
   float keep=.65*saturate(1-abs(lumin(hist.rgb)-lumin(fx.rgb))/max(.0001,lumin(hist.rgb)+lumin(fx.rgb)));
   fx.rgb=lerp(fx.rgb,min(hist.rgb,peakSpec),keep);
   fx.w=lerp(fx.w,clamp(hist.w,fx.w-.045,fx.w+.045),.52*saturate(fx.w*32));
  }
 }
 resultSurface[id]=fx;
 if(opt.z>0&&all(uv>0)&&all(uv<1)&&prev.w>0&&abs(old.w-z)<min(.018,.009*z))val=lerp(val,min(old.rgb,val+.08),.80);
 filtered[id]=float4(val,min(z,60000));
}
float skinAt(float3 p,float3 v){
 RayDesc ray={p+v*.003,0,-v,.006};
 RayQuery<RAY_FLAG_FORCE_OPAQUE> q;
 q.TraceRayInline(scene,0,255,ray);while(q.Proceed()){}
 if(q.CommittedStatus()!=COMMITTED_TRIANGLE_HIT)return 0;
 if(tris[q.CommittedPrimitiveIndex()].color.g>=0)return 0;
 return 1-smoothstep(.0008,.003,abs(q.CommittedRayT()-.003));
}
float3 diffuseSkin(int2 id,float3 p,float3 base){
 float3 sum=base,weight=1;
 float pitch=max(.00005,length(deriv(p,id,int2(1,0))));
 float radius=clamp(.018/pitch,2,42);
 float3 chroma=base/(.06+lumin(base));
 [unroll]for(int j=0;j<24;j++){
  float a=j*2.39996;float t=(j+.5)/24.;
  int2 q=clamp(id+int2(round(float2(cos(a),sin(a))*radius*t)),0,int2(dims.xy)-1);
  float3 delta=world(q)-p;
  float3 sampleCol=image[q].rgb;
  float3 dc=sampleCol/(.06+lumin(sampleCol))-chroma;
  float3 w=exp(-dot(delta,delta)*float3(5500,15500,34000)-3*dot(dc,dc));
  sum+=sampleCol*w;weight+=w;
 }
 float3 scatter=sum/weight;
 // Diffuse local contrast without a pose-dependent tint on flat surfaces.
 scatter=base+clamp(scatter-base,-.045,.045);
 return lerp(base,scatter,.76*effects.y);
}
float3 finishLighting(int2 id,float3 col){
 if(effects.y>0&&depth[id]>0){
  float3 p=world(id),v=normalize(eye.xyz-p);
  float mask=skinAt(p,v);
  if(mask>0)col+=mask*(diffuseSkin(id,p,image[id].rgb)-image[id].rgb);
 }
 col=max(0,col);
 if(effects.z>0){
  float peak=max(col.r,max(col.g,col.b));
  float x=max(0,peak-.55);
  float shoulder=.55+.45*x/(.45+x);
  col*=lerp(1,min(1,shoulder/max(.0001,peak)),effects.z);
 }
 return col;
}
// Independent, deterministic mirror rays. Store receiver distance for edge-aware upsampling.
[numthreads(8,8,1)]
void reflectHQ(uint2 id:SV_DispatchThreadID){
 if(any(id>=uint2(reflectionDims.xy)))return;
 int2 px=int2((id+.5)*dims.xy/reflectionDims.xy);
 float3 p=world(px),v=eye.xyz-p;
 float z=length(v);
 surface[id]=0;
 if(depth[px]<=0||z<.01||z>40)return;
 v/=z;
 float3 n=cross(deriv(p,px,int2(1,0)),deriv(p,px,int2(0,1)));
 if(dot(n,n)<1e-18)return;
 n=normalize(n);if(dot(n,v)<0)n=-n;
 float3 spec=surfaceLight(p,n,v,true).rgb;
 surface[id]=float4(all(isfinite(spec))?spec:0,z);
}
float3 readSpec(uint2 id,float z){
 if(all(reflectionDims.xy==dims.xy))return surface[id].rgb;
 float2 q=(id+.5)*reflectionDims.xy/dims.xy-.5;
 int2 first=int2(floor(q));float2 f=frac(q);
 float3 value=0;float sum=0;
 [unroll]for(int y=0;y<2;y++)[unroll]for(int x=0;x<2;x++){
  float4 tap=surface[clamp(first+int2(x,y),0,int2(reflectionDims.xy)-1)];
  float w=(x?f.x:1-f.x)*(y?f.y:1-f.y)*saturate(1-abs(tap.w-z)/clamp(z*.012,.008,.05));
  value+=w*tap.rgb;sum+=w;
 }
 return value/max(sum,.001);
}
[numthreads(8,8,1)]
void combine(uint2 id:SV_DispatchThreadID){
 if(any(id>=uint2(dims.xy)))return;
 float2 q=(id+.5)*dims.zw/dims.xy-.5;float3 s=0;float4 fx=0;float total=0;
 float contact=0,contactWeight=0;
 float z=length(world(id)-eye.xyz);
 [unroll]for(int y=-1;y<=1;y++)[unroll]for(int x=-1;x<=1;x++){
  int2 j=clamp(int2(round(q))+int2(x,y),0,int2(dims.zw)-1);
  float4 a=filtered[j];
  float w=exp(-.85*dot(j-q,j-q)-abs(a.w-z)*50/max(.2,z));
  if(controls.x>0){
   float cw=w*saturate(1-abs(a.w-z)/clamp(.012*z,.008,.04));
   contact+=cw*gi[j].w;contactWeight+=cw;
  }
  fx+=resultSurface[j]*w;s+=a.rgb*w;total+=w;
 }
 float4 c=image[id];float3 delta=depth[id]>0?s/max(total,.001):0;
 fx=depth[id]>0?fx/max(total,.001):0;
 if(reflectionDims.x>0&&depth[id]>0)fx.rgb=readSpec(id,z);
 float ao=(1-saturate(fx.w))*(1-saturate(contact/max(.001,contactWeight)));
 // VaM provides a composited frame. Approximate the ambient component, protect highlights.
 float ambient=depth[id]>0?controls.w/(1+2*max(0,lumin(c.rgb))):0;
 // Prevent the extra bounce from washing out unlit / very dark surfaces.
 float3 bounced=opt.x*delta*sqrt(ao);
 float limit=.006+.48*max(0,lumin(c.rgb));
 bounced*=limit/(limit+lumin(bounced));
 float3 combined=c.rgb*(1-ambient)*ao+bounced+fx.rgb;
 dst[id]=float4(opt.w>0?delta*3:finishLighting(id,combined),c.a);
}
