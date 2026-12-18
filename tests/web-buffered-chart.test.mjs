import { test } from "node:test";
import assert from "node:assert/strict";
import { ChartTimeline, ChartSamplingClock, trafficViewportScale, trafficSeries, trafficCurveValue, sampleSegments, TRAFFIC_DATA_UPDATE_MS, ChartValueMotion } from "../src/LanPod.App/Web/chart.js";

const samples = [
  { time: 0, download: 100, upload: 100 },
  { time: 5000, download: 100, upload: 100 },
  { time: 10000, download: 1_000_000, upload: 100 },
  { time: 15000, download: 100, upload: 100 },
];

test("live playback moves at real-time speed through cached responses and resumes without history replay", () => {
  const clock = new ChartTimeline();
  clock.observe(1000, 5, 50);
  assert.equal(clock.read(50), 1000);
  assert.equal(clock.read(52.5), 1002.5);
  clock.observe(1000, 5, 53);
  assert.equal(clock.read(53), 1003);
  clock.observe(1300, 5, 350);
  assert.equal(clock.read(350), 1300);
  assert.equal(clock.read(351), 1301);
});

test("a buffered peak changes the Y axis only as its visible rise enters the viewport", () => {
  assert.deepEqual(trafficViewportScale(samples, 1, 5000), { min: 0, max: 120 });
  const entering = trafficViewportScale(samples, 1, 6000);
  assert.ok(entering.max > 10_000 && entering.max < 200_000,
    `The partially visible rise should control the scale, got ${entering.max}`);
  const nearPeak = trafficViewportScale(samples, 1, 9000);
  // Mirror positions add to the two endpoint bounds, including 10% axis padding.
  assert.ok(Math.abs(nearPeak.max + entering.max - (1_099_990 + 100)) < .001);
  assert.ok(nearPeak.max > entering.max && nearPeak.max < 1_099_990);
  assert.equal(trafficViewportScale(samples, 1, 10000).max, 1_099_990);
});

test("an old peak beyond the left clip cannot set the scale for the entire visible descending segment", () => {
  const points = [{ time: 0, download: 1_000_000, upload: null }, { time: 120000, download: 100, upload: null }];
  const scale = trafficViewportScale(points, 1, 120000);
  assert.ok(scale.max > 100 && scale.max < 600_000, `Hidden left peak affected the scale: ${scale.max}`);
});

test("a flat visible interval keeps its scale while a hidden peak waits in the buffer", () => {
  for(let now=17;now<5000;now+=17)
    assert.deepEqual(trafficViewportScale(samples,1,now),{min:0,max:120});
});

test("streaming keeps complete Bezier cubics and settled history stable without extending the buffer", () => {
  const clock=new ChartTimeline();
  let source=[],previous=null,checked=0;
  for(let i=0;i<180;i++){
    if(i%5===0)source.push({time:i*1000,receivedTime:i*1000+123,download:100+(i*193)%997});
    clock.observe(i,5,i);assert.equal(clock.read(i),i);
    const frame=()=>trafficSeries(source,"download",t=>t/1000,v=>-v/1024,0,true);
    const start=frame(),middle=frame(),curve=frame();
    if(previous?.segments.length)assert.deepEqual(start.segments.slice(0,previous.segments.length),previous.segments);
    const expected=sampleSegments(source.map(p=>[p.time/1000,-p.download/1024]),true);
    assert.equal(curve.segments.length,Math.max(0,3*(source.length-1)-1),"A real interval was split into a visible seam");
    for(let j=0;j<expected.length;j++)for(let k=0;k<4;k++)for(let c=0;c<2;c++)
      assert.ok(Math.abs(curve.segments[j][k][c]-expected[j][k][c])<1e-9,"Settled geometry differs from the time-domain curve");
    if(previous?.segments.length){
      const right=previous.segments.at(-1)[3][0];
      for(let x=previous.points[0][0];x<=right;x+=.071){
        assert.ok(Math.abs(trafficCurveValue(previous.points,previous.segments,x)-trafficCurveValue(curve.points,curve.segments,x))<1e-8,
          `Settled history changed at wall=${i},x=${x}`);checked++;
      }
    }
    for(const sample of source.slice(0,-1))if(curve.segments.length)
      assert.ok(Math.abs(trafficCurveValue(curve.points,curve.segments,sample.time/1000)+sample.download/1024)<1e-8);
    for(const c of [start,middle,curve])for(const segment of c.segments)for(const control of segment)
      assert.ok(control[1]>=Math.min(segment[0][1],segment[3][1])-1e-9&&control[1]<=Math.max(segment[0][1],segment[3][1])+1e-9);
    previous=curve;
  }
  assert.ok(checked>100000);
});

test("appending and scaling preserve all previous intervals from the first frame",()=>{
  const samples=[{time:0,download:700},{time:5000,download:300},{time:10000,download:800}];
  const draw=scale=>trafficSeries(samples,"download",t=>t/1000,v=>-v*scale,0,true);
  const original=draw(1);
  const scaled=draw(800);
  scaled.segments.forEach((s,i)=>s.forEach(([x,y],j)=>{
    assert.ok(Math.abs(x-original.segments[i][j][0])<1e-10);
    assert.ok(Math.abs(y/800-original.segments[i][j][1])<1e-9);
  }));
  samples.push({time:15000,download:1200});
  const start=draw(1),end=draw(1);
  assert.equal(start.path,end.path);
  assert.equal(start.segments.length,8);assert.equal(end.segments.length,8);
  assert.deepEqual(end.segments.slice(0,-3),original.segments);
});

test("viewport shares the sampling phase so a four-second coordinate offset cannot create a right-edge gap",()=>{
  for(const phase of [-18,-4,0,4,18]){
    const source=new ChartTimeline(),sampling=new ChartSamplingClock();
    const points=Array.from({length:15},(_,i)=>({time:(900+i*5+phase)*1000,receivedTime:(900+i*5)*1000}));

    for(let tick=0;tick<5;tick+=.016){
      const wall=970+tick;
      source.observe(wall,5,tick);
      const end=sampling.read(points,source.read(tick)*1000,tick*1000,5)/1000;
      assert.ok(Math.abs(end-wall-phase+7)<1e-7 && end<=968.5+phase);
      assert.ok(sampling.live);
    }
  }
});

test("refining the initial period from 4.75 to 5 seconds never resets playback",()=>{
  const clock=new ChartSamplingClock();
  const samples=[0,4750,9500,14250].map(time=>({time,receivedTime:time,intervalSeconds:4.75}));
  let previous;
  for(let tick=0;tick<9500;tick+=10){
    if(tick===5000)samples.push({time:19250,receivedTime:19250,intervalSeconds:5});
    const end=clock.read(samples,14250+tick,tick,5);
    if(previous!==undefined)assert.ok(Math.abs(end-previous-10)<.201);
    assert.ok(end<=samples.at(-1).time-1500);
    previous=end;
  }
});

test("slow cadence drift and polling jitter stay covered without pausing, retiming history or extending latency",()=>{
  for(const period of [2.5,5,10]){
    const source=new ChartTimeline(),sampling=new ChartSamplingClock();
    const points=[];let next=-20,previousEnd=null,minCoverage=Infinity;
    for(let i=0;i<36000;i++){
      const wall=i/10;
      while(next*(period+.02)+(next%2===0?.25:-.25)<=wall){
        const received=next*(period+.02)+(next%2===0?.25:-.25);
        points.push({time:(next*period-4)*1000,receivedTime:received*1000});next++;

      }
      source.observe(wall,period,wall);
      const latest=points.at(-1);
      const end=sampling.read(points,source.read(wall)*1000,wall*1000,period)/1000;
      const coverage=latest.time/1000-Math.min(period/3,1.5)-end;
      assert.ok(sampling.live && coverage>=-1e-8 && end>=latest.time/1000-period-2.8);
      minCoverage=Math.min(minCoverage,coverage);
      if(previousEnd!==null)assert.ok(end-previousEnd>=.09799&&end-previousEnd<=.10201,"Playback paused or jumped");
      previousEnd=end;
    }
    assert.ok(minCoverage>=-1e-8);
    const before=sampling.read(points,3600000,3600000,period);
    assert.equal(sampling.read([],3600100,3600100,period),3600100);
    sampling.reset();
    assert.ok(Number.isFinite(sampling.read(points,3900000,3900000,period)));
    assert.equal(sampling.live,false);
    assert.ok(Number.isFinite(before));
  }
});

test("axis contraction uses a longer interruptible duration while the selector retains 220ms",()=>{
  const motion=new ChartValueMotion(120000,12000,1000);
  assert.ok(motion.read(1270,TRAFFIC_DATA_UPDATE_MS)>12000);
  assert.equal(motion.read(1000+TRAFFIC_DATA_UPDATE_MS,TRAFFIC_DATA_UPDATE_MS),12000);
  const reversed=motion.retarget(50000,1300,TRAFFIC_DATA_UPDATE_MS);
  assert.equal(reversed.from,motion.read(1300,TRAFFIC_DATA_UPDATE_MS));
  assert.equal(reversed.read(1300+TRAFFIC_DATA_UPDATE_MS,TRAFFIC_DATA_UPDATE_MS),50000);
  const selector=new ChartValueMotion(1,5,1000);
  assert.equal(selector.read(1220,220),5);
  assert.equal(motion.read(1000,0),12000);
});

test("unchanged snapshots preserve the entire curve",()=>{
  const samples=[{time:0,download:700},{time:5000,download:300},{time:10000,download:800}];
  const draw=()=>trafficSeries(samples.map(s=>({...s})),"download",t=>t/1000,v=>-v/1024,0,true);
  const old=draw();
  samples.push({time:15000,download:1200});
  const start=draw();
  assert.ok(start.path.startsWith(old.path));
  const end=draw();
  assert.deepEqual(end,start,"An identical snapshot changed the finished curve");
  const expected=sampleSegments(samples.map(p=>[p.time/1000,-p.download/1024]),true);
  for(let i=0;i<expected.length;i++)for(let j=0;j<4;j++)for(let k=0;k<2;k++)
    assert.ok(Math.abs(end.segments[i][j][k]-expected[i][j][k])<1e-9);
});
