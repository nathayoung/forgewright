const {chromium}=require('playwright');const fs=require('fs');
const out=process.argv[2];fs.mkdirSync(out,{recursive:true});
const big=fs.readFileSync('moth.svg').toString('base64'), small=fs.readFileSync('moth-small.svg').toString('base64');
// [file, w, h, logo fraction of the limiting side]
const jobs=[];
const scales={100:1,125:1.25,150:1.5,200:2,400:4};
for(const [s,f] of Object.entries(scales)){
  jobs.push([`Square44x44Logo.scale-${s}.png`,44*f,44*f,0.92]);
  jobs.push([`Square150x150Logo.scale-${s}.png`,150*f,150*f,0.62]);
  jobs.push([`Wide310x150Logo.scale-${s}.png`,310*f,150*f,0.62]);
  jobs.push([`SplashScreen.scale-${s}.png`,620*f,300*f,0.5]);
  jobs.push([`LockScreenLogo.scale-${s}.png`,24*f,24*f,0.92]);
  jobs.push([`StoreLogo.scale-${s}.png`,50*f,50*f,0.92]);
}
for(const t of [16,20,24,30,32,36,40,48,60,64,72,80,96,256]) for(const alt of ['','_altform-unplated','_altform-lightunplated'])
  jobs.push([`Square44x44Logo.targetsize-${t}${alt}.png`,t,t,t<=24?1:0.94]);
for(const t of [16,24,32,48,64,256]) jobs.push([`ico-${t}.png`,t,t,t<=24?1:0.94]);
(async()=>{const b=await chromium.launch();const p=await b.newPage({deviceScaleFactor:1});
for(const [n,w,h,frac] of jobs){
  const src=(Math.min(w,h)<=36?small:big);
  // logo aspect 224:190
  let lw=w*frac, lh=lw*190/224; if(lh>h*frac){lh=h*frac;lw=lh*224/190;}
  await p.setViewportSize({width:Math.round(w),height:Math.round(h)});
  await p.setContent(`<style>html,body{margin:0;background:transparent}</style><div style="width:${Math.round(w)}px;height:${Math.round(h)}px;display:flex;align-items:center;justify-content:center"><img src="data:image/svg+xml;base64,${src}" style="width:${lw}px;height:${lh}px"></div>`);
  await p.screenshot({path:`${out}/${n}`,omitBackground:true});
}
await b.close();})();
