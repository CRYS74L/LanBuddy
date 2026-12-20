import { test } from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import {
  trafficScale,
  trafficCurve,
} from "../src/LanBuddy.App/Web/chart.js";
import { rate, total, duration } from "../src/LanBuddy.App/Web/ui.js";
import * as chartFunctions from "../src/LanBuddy.App/Web/chart.js";

test("chart ingestion preserves equally spaced subsecond coordinates and original arrival identity",()=>{
 const origin=Date.parse("2026-10-25T00:00:00.125Z");
 const raw=[0,.25,.5,.75,1].map((t,i)=>({at:new Date(origin+t*1000).toISOString(),
  receivedAt:new Date(origin+t*1000+(i%2)*70).toISOString(),intervalSeconds:.25,upload:i===2?19:0,download:i===2?29:0}));
 const actual=chartFunctions.prepareTrafficData(raw);
 assert.equal(actual.length,raw.length);
 actual.forEach((p,i)=>{assert.equal(p.time,origin+i*250);assert.equal(p.receivedTime,Date.parse(raw[i].receivedAt));});
 const curve=chartFunctions.trafficSeries(actual,"download",t=>(t-origin)/1000,v=>v,0);
 for(let i=0;i<100;i++){
  const d=i/400;
  assert.ok(Math.abs(chartFunctions.trafficCurveValue(curve.points,curve.segments,.5-d)-chartFunctions.trafficCurveValue(curve.points,curve.segments,.5+d))<1e-7);
 }
});

test("missing batches split both line and area without creating a false bridge",()=>{
 const samples=[{time:0,download:1},{time:5000,download:2},{time:25000,download:100,startsNewSegment:true},{time:30000,download:200}];
 const series=chartFunctions.trafficSeries(samples,"download",t=>t/1000,v=>v,0);
 assert.equal((series.path.match(/M/g)||[]).length,2);
 assert.equal((series.area.match(/Z/g)||[]).length,2);
 assert.equal(chartFunctions.trafficCurveBounds(series.points,series.segments,10,20),null);
 assert.equal(series.segments.length,20);
});

test("a series ends at its last measurement without a horizontal extrapolation",()=>{
  const points=[{time:1000,download:1024},{time:5000,download:2048}];
  const series=chartFunctions.trafficSeries(points,"download",t=>t/1000,v=>v,0);
  assert.deepEqual(series.points,[[1,1024],[5,2048]]);
  assert.equal(series.segments.at(-1)[3][0],5);
  assert.ok(series.path.endsWith(series.segments.at(-1)[3].join(",")));
  assert.ok(!series.path.includes("H"));
  assert.equal(points.length,2);
});

test("the first frame and a resumed frame enter the current live window without replaying old samples",()=>{
  const timeline=new chartFunctions.ChartTimeline();
  timeline.observe(1000,5,50);
  assert.equal(timeline.read(50),1000);
  timeline.observe(1300,5,350);
  assert.equal(timeline.read(350),1300);
  const first=timeline.read(350);
  assert.equal(timeline.read(351)-first,1);
});

test("cached server timestamps cannot restart or accelerate the per-frame clock",()=>{
  const timeline=new chartFunctions.ChartTimeline();
  for(let frame=0;frame<240;frame++) {
    const tick=50+frame/120;
    timeline.observe(1000,5,tick);
    assert.ok(Math.abs(timeline.read(tick)-(1000+frame/120))<1e-9);
  }
});

test("axis bounds ignore expired data and peaks outside the visible time window",()=>{
  assert.deepEqual(chartFunctions.trafficViewportScale([{time:-28800000,upload:1,download:900000}],1,0),{min:0,max:1024});
  const entering=chartFunctions.trafficViewportScale([{time:0,upload:100,download:100},{time:2000,upload:900000,download:900000}],1,1000);
  assert.equal(entering.min,0);
  const points=[[0,100],[2,900000]];
  const visible=chartFunctions.trafficCurveValue(points,chartFunctions.sampleSegments(points),1);
  assert.ok(Math.abs(entering.max-(visible+(visible-100)*.1))<.0001);
  assert.ok(Math.abs(entering.max-495045)<1e-6);
});

test("time coordinates keep their complete set while the window advances through fractional seconds", () => {
  const data=Array.from({length:661},(_,i)=>({at:new Date(i*1000).toISOString(),upload:i,download:i*2}));
  for(const range of [1,5,10]) {
    const counts=new Set();
    for(let fraction=0;fraction<1000;fraction+=17) {
      const end=659000+fraction,start=end-range*60000;
      const slots=chartFunctions.trafficSlots(data,range,end).filter(s=>s.time>=start&&s.time<=end);
      const ticks=chartFunctions.trafficTimeAxis(slots,range,60,820);
      counts.add(ticks.length);
      assert.equal(ticks[0].x,60);
      assert.equal(ticks.at(-1).x,820);
    }
    assert.deepEqual([...counts],[range===10?8:6]);
  }
});

test("chart changes finish at the selector duration and rapid reversals keep their current frame", () => {
  for (const duration of [220, 480]) {
    const motion = new chartFunctions.ChartValueMotion(1, 10, 1000);
    assert.equal(motion.read(1000, duration), 1);
    assert.ok(motion.read(1000 + duration / 2, duration) > 1);
    assert.ok(motion.read(1000 + duration / 2, duration) < 10);
    assert.equal(motion.read(1000 + duration, duration), 10);
    const reversal = motion.retarget(5, 1000 + duration / 3, duration);
    assert.equal(reversal.from, motion.read(1000 + duration / 3, duration));
    assert.equal(reversal.read(1000 + duration / 3 + duration, duration), 5);
    assert.equal(motion.read(1000, 0), 10);
  }
});

test("range zoom retains whole-second samples and never interpolates measured rates", () => {
  const samples = Array.from({ length: 601 }, (_, i) => ({ at: new Date(i * 1000).toISOString(), upload: i, download: i * 2 }));
  for (const range of [1, 1.3, 3.5, 5, 7.7, 10]) {
    const slots = chartFunctions.trafficSlots(samples, 10, 600000, range);
    assert.ok(slots.some(p => p.time === 600000));
    assert.ok(slots.every(p => p.time % 1000 === 0));
    assert.ok(slots.filter(p => !p.placeholder).every(p => p.upload === p.time / 1000 && p.download === p.upload * 2));
  }
});

test("zoom preserves normalized Bezier controls", () => {
  const samples = [{ time: 0, upload: 0 }, { time: 5000, upload: 30 }, { time: 10000, upload: 0 }];
  const draw=scale=>chartFunctions.trafficSeries(samples,"upload",t=>t*scale/1000,v=>-v,0);
  const actual=draw(12).segments.map(s=>s.map(([x,y])=>[x/6,y]));
  const expected=draw(2).segments;
  actual.forEach((s,i)=>s.forEach(([x,y],j)=>{
    assert.ok(Math.abs(x-expected[i][j][0])<1e-10);
    assert.ok(Math.abs(y-expected[i][j][1])<1e-10);
  }));
});

test("retained series keeps byte-level rates before the viewport scales them", () => {
  const series=chartFunctions.trafficSeries([{time:0,upload:1},{time:1000,upload:2}],"upload",t=>t/1000,v=>-v/1024,0);
  assert.deepEqual(series.points,[[0,-1/1024],[1,-2/1024]]);
});

test("fixed slots end at the latest received sample, keep missing directions unknown", () => {
  assert.equal(typeof chartFunctions.trafficSlots, "function");
  const slots = chartFunctions.trafficSlots(
    [
      { at: "2026-10-05T00:00:00.120Z", upload: 7, download: null },
      { at: "2026-10-05T00:00:00.990Z", upload: 0, download: null },
      { at: "2026-10-05T00:00:02.450Z", upload: null, download: 40 },
    ],
    1,
  );
  assert.equal(slots.length, 61);
  assert.equal(slots[0].time, Date.parse("2026-10-04T23:59:02Z"));
  assert.equal(slots[60].time, Date.parse("2026-10-05T00:00:02Z"));
  assert.equal(slots[58].upload, 0);
  assert.equal(slots[58].download, null);
  assert.equal(slots[59].placeholder, true);
  assert.equal(slots[59].upload, null);
  assert.equal(slots[60].upload, null);
  assert.equal(slots[60].download, 40);
  assert.deepEqual(chartFunctions.trafficSlots([], 10), []);
});

test("hover chooses a fixed time slot and does not borrow a distant real sample", () => {
  assert.equal(typeof chartFunctions.trafficHoverIndex, "function");
  const slots = Array.from({ length: 61 }, (_, i) => ({
    placeholder: i !== 60,
  }));
  assert.equal(chartFunctions.trafficHoverIndex(slots, 300, 60, 660), null);
  assert.equal(chartFunctions.trafficHoverIndex(slots, 659, 60, 660), 60);
  assert.equal(chartFunctions.trafficHoverIndex(slots, 59, 60, 660), null);
  assert.equal(chartFunctions.trafficHoverIndex(slots, 661, 60, 660), null);
});

test("normalized slots and time-axis labels keep the server timestamp offset", () => {
  const slots = chartFunctions.trafficSlots(
    [{ at: "2026-10-05T00:20:02.900+08:00", upload: 12, download: null }],
    1,
  );
  assert.equal(slots.at(-1).at, "2026-10-05T00:20:02+08:00");
  assert.equal(slots[0].at, "2026-10-05T00:19:02+08:00");
  const labels = chartFunctions.trafficTimeAxis(slots, 1, 60, 560);
  assert.equal(labels[0].at, "2026-10-05T00:19:02+08:00");
  assert.equal(labels.at(-1).at, "2026-10-05T00:20:02+08:00");
});

test("one-minute SVG labels include hours across midnight, including on narrow plots",()=>{
  const at="2026-01-02T00:00:30+08:00",end=Date.parse(at);
  const node=()=>({getAttribute(){},setAttribute(){}});
  for(const [range,width,count] of [[1,500,6],[1,240,4],[1,90,1],[5,500,6],[10,500,8]]){
    const chart={width,height:170,gridSize:width+":170",start:end-range*60000,
      left:60,right:60+width,top:23,bottom:138,samples:[{at}],min:0,max:1,
      rateLabels:Array.from({length:3},node),timeLabels:Array.from({length:count},node)};
    chartFunctions.TrafficChart.prototype.drawAxes.call(chart,range,end);
    const labels=chart.timeLabels.map(n=>n.textContent);
    if(range===1){
      assert.equal(labels[0],"23:59:30");
      if(count>1)assert.equal(labels.at(-1),"00:00:30");
      assert.ok(labels.every(value=>/^\d{2}:\d{2}:\d{2}$/.test(value)));
    }else assert.equal(labels.at(-1),"00:00");
  }
});

test("time axis distributes coordinates evenly and respects the minimum pixel spacing", () => {
  assert.equal(typeof chartFunctions.trafficTimeAxis, "function");
  const minute = Array.from({ length: 61 }, (_, i) => ({ time: i * 1000 }));
  assert.deepEqual(
    chartFunctions.trafficTimeAxis(minute, 1, 60, 560).map((p) => p.index),
    [0, 12, 24, 36, 48, 60],
  );
  const ten = Array.from({ length: 601 }, (_, i) => ({ time: i * 1000 }));
  assert.deepEqual(
    chartFunctions.trafficTimeAxis(ten, 10, 60, 560).map((p) => p.index),
    [0, 86, 171, 257, 343, 429, 514, 600],
  );
  assert.deepEqual(
    chartFunctions.trafficTimeAxis(ten, 10, 60, 90).map((p) => p.index),
    [0],
  );
});

test("series connects real samples across placeholders without generating zero points", () => {
  assert.equal(typeof chartFunctions.trafficSeries, "function");
  const samples = [
    { time: 0, upload: 10, download: null },
    { time: 1000, upload: null, download: null, placeholder: true },
    { time: 9000, upload: 20, download: 30 },
  ];
  const up=chartFunctions.trafficSeries(samples,"upload",t=>t/100,v=>40-v,50);
  assert.deepEqual(up.points,[[0,30],[90,20]]);
  assert.equal(up.segments.length,10);
  assert.ok(up.path.startsWith("M0,") && up.path.endsWith(up.segments.at(-1)[3].join(",")));
  assert.equal(up.area,up.path+"L90,50L0,50Z");
  assert.ok(up.segments.flat().every(([x,y])=>x>=0&&x<=90&&y>=20&&y<=30));
  assert.deepEqual(
    chartFunctions.trafficSeries(
      samples,
      "download",
      (t) => t / 100,
      (v) => 40 - v,
      50,
    ),
    {
      path: "M90,10l0,0",
      area: "",
      points: [[90, 10]],
      segments: [],
    },
  );
  assert.deepEqual(
    trafficScale([
      { upload: null, download: null, placeholder: true },
      { upload: 100, download: 200 },
    ]),
    { min: 90, max: 210 },
  );
  assert.deepEqual(trafficScale([{ upload: null, download: null }]), {
    min: 0,
    max: 1024,
  });
});

test("tooltip tries native right 12px then left 12px and stays within narrow bounds", () => {
  assert.equal(typeof chartFunctions.trafficTooltipPosition, "function");
  assert.deepEqual(
    chartFunctions.trafficTooltipPosition(200, 100, 60, 600, 23, 200, 80),
    { x: 212, y: 31 },
  );
  assert.deepEqual(
    chartFunctions.trafficTooltipPosition(550, 100, 60, 600, 23, 200, 80),
    { x: 438, y: 31 },
  );
  assert.deepEqual(
    chartFunctions.trafficTooltipPosition(80, 100, 60, 140, 23, 100, 80),
    { x: 60, y: 25 },
  );
});
test("traffic trend rounds measured vertices and preserves interior segments", () => {
  const wave=trafficCurve([[0,10],[10,0],[20,10]]);
  assert.ok(wave.startsWith("M0,") && wave.includes(" 10,1.46081") && wave.includes(" 20,"));
  assert.equal(wave.split("C").length,21);
  assert.equal(trafficCurve([[5, 8]]), "");
});
test("small real traffic stays visible, empty history has a safe scale", () => {
  assert.ok(trafficScale([{ upload: 0, download: 40 }]).max < 100);
  assert.deepEqual(trafficScale([]), { min: 0, max: 1024 });
  assert.deepEqual(trafficScale([{ upload: 0, download: 0 }]), {
    min: 0,
    max: 1024,
  });
});
test("unknown data is not presented as zero and byte units match the desktop", () => {
  assert.equal(rate(null), "—");
  assert.equal(rate(512), "0.50\u2009KB/s");
  assert.equal(rate(7), "0.01\u2009KB/s");
  assert.equal(total(1024 ** 3), "1.00\u2009GB");
  assert.equal(total(0), "0.00\u2009B");
  assert.equal(rate(234567), "229\u2009KB/s");
  assert.equal(total(67891234), "64.7\u2009MB");
});
test("session duration uses both endpoints and handles long sessions", () => {
  assert.equal(
    duration("2026-09-20T00:00:00Z", "2026-09-22T03:40:00Z"),
    "2\u2009天\u20093\u2009小时",
  );
  assert.equal(
    duration("2026-09-20T00:00:00Z", "2026-09-20T00:00:10Z"),
    "0\u2009分钟",
  );
});

test("appending a spike preserves interior segments and curves stay bounded", () => {
 const points = [[0, 0], [9, 30], [21, 0]];
 assert.equal(trafficCurve([...points, [27, 90]]).split("C")[1], trafficCurve(points).split("C")[1]);
 const knots = [chartFunctions.sampleSegments(points)[0][0],...chartFunctions.sampleSegments(points).map(s=>s[3])];
 assert.deepEqual(knots.filter((_,i)=>i%10===0).map(p=>p[0]),[0,9,21]);
 assert.ok(Math.abs(knots[10][1]-25.6175689183652)<1e-9);
 const commands = trafficCurve(points).split("C").slice(1);
 commands.forEach((command, i) => {
  const v = command.trim().split(/[ ,]+/).map(Number), a = knots[i], b = knots[i+1];
  assert.deepEqual(v.slice(4), b);
  for (let k=0;k<=100;k++) {
   const t=k/100,u=1-t,y=u*u*u*a[1]+3*u*u*t*v[1]+3*u*t*t*v[3]+t*t*t*b[1];
   assert.ok(y>=0 && y<=30, "Trend overshot the measured range");
  }
 });
});

test("equal-time 0,30,0 is symmetric and joins share a tangent", () => {
 const points=[[0,0],[5,30],[10,0]], segments=chartFunctions.echartsSegments(points,12,2);
 function value(i,t){const [a,c1,c2,b]=segments[i],u=1-t;
 return u*u*u*a[1]+3*u*u*t*c1[1]+3*u*t*t*c2[1]+t*t*t*b[1];}
 for(let k=0;k<=100;k++)assert.ok(Math.abs(value(0,k/100)-value(1,1-k/100))<1e-9);
 assert.equal(segments[0][2][1],30);
 assert.equal(segments[1][1][1],30);
 assert.ok(segments[0][2][0]<5&&segments[1][1][0]>5);
});

test("ECharts geometry matches the original 6.0.0 package at every control point",()=>{
 const fixture=JSON.parse(readFileSync(new URL("./fixtures/echarts-6.0.0-curves.json",import.meta.url)));
 let coordinates=0;
 for(const example of fixture.cases){
  const actual=chartFunctions.echartsSegments(example.points,example.scaleX,example.scaleY);
  assert.equal(actual.length,example.segments.length,example.name);
  actual.forEach((segment,i)=>segment.forEach((p,j)=>p.forEach((v,k)=>{
   const expected=example.segments[i][j][k];coordinates++;
   assert.ok(Math.abs(v-expected)<=1e-10*Math.max(1,Math.abs(expected)),example.name);
  })));
 }
 assert.ok(coordinates>15000);
});

test("appending samples never moves the previous terminal controls or knots",()=>{
 const initial=[{time:0,upload:0},{time:5000,upload:30},{time:10000,upload:10}];
 const draw=data=>chartFunctions.trafficSeries(data,"upload",t=>t/1000,v=>-v,0,true);
 const start=draw(initial);
 const appended=[...initial,{time:15000,upload:5}];
 const middle=draw(appended),end=draw([...appended,{time:20000,upload:200}]);
 assert.ok(middle.path.startsWith(start.path) && end.path.startsWith(middle.path));
 assert.deepEqual(middle.points,appended.map(p=>[p.time/1000,-p.upload]));
 for(const {points,segments} of [start,middle,end])for(let i=1;i<points.length-1;i++){
   const [x,y]=segments[10*i-1][3];
   assert.equal(x,points[i][0]);
   assert.ok(Math.abs(y-.8539189639455065*points[i][1]-.0730405180272468*(points[i-1][1]+points[i+1][1]))<1e-9);
 }
 assert.deepEqual(end.segments,chartFunctions.sampleSegments(end.points,true));
 // Pruning the history's origin must not drag retained controls through time.
 const shifted=chartFunctions.trafficSeries(appended.slice(1),"upload",t=>(t-5000)/1000,v=>-v,0);
 assert.ok(shifted.segments.every(s=>s.slice(1,3).every(c=>c[0]>=s[0][0]&&c[0]<=s[3][0])));
});
test("wall time advances the viewport without generating traffic", () => {
 const samples=[{at:"2026-10-05T00:00:00Z",upload:0,download:30}];
 const slots=chartFunctions.trafficSlots(samples,1,Date.parse("2026-10-05T00:00:04Z"));
 assert.equal(slots.filter(s=>!s.placeholder).length,1);
 assert.equal(slots.at(-1).download,null);
 assert.equal(slots.at(-5).download,30);
});

test("the viewport follows source time at normal speed while keeping original samples", () => {
 const clock=new chartFunctions.ChartTimeline();
 clock.observe(10,5,100);
 assert.equal(clock.read(102.5),12.5);
 assert.equal(clock.read(106),16);
 clock.observe(15,5,105);
 assert.equal(clock.read(105),15);
 assert.equal(clock.read(107.5),17.5);
 assert.equal(clock.read(999),909);
 const slots=chartFunctions.trafficSlots([
  {at:"2026-10-05T00:00:05Z",upload:0,download:0},
  {at:"2026-10-05T00:00:10Z",upload:30,download:30}
 ],1,Date.parse("2026-10-05T00:00:07Z"));
 assert.equal(slots.at(-1).download,30);
 assert.ok(slots.at(-1).time>Date.parse("2026-10-05T00:00:07Z"));
});

test("left boundary retains predecessor points for clipping instead of dropping a segment", () => {
 const start=Date.parse("2026-10-05T00:00:00Z");
 const points=Array.from({length:16},(_,i)=>({at:new Date(start+i*5000).toISOString(),upload:i,download:i}));
 const slots=chartFunctions.trafficSlots(points,1,start+72000);
 const actual=slots.filter(s=>!s.placeholder);
 assert.ok(actual[0].time<start+12000);
 assert.ok(actual.filter(s=>s.time<start+12000).length>=2);
});

test("multi-step peaks, valleys and alternating waves retain symmetry at subpixel spacing",()=>{
  for(const values of [[0,1,6,9,6,1,0],[7,2,8,1,8,2,7],[8,8,0,8,8],[0,0,1,1,9,1,1,0,0]]){
    const data=values.map((download,i)=>({time:i*250,download}));
    const draw=(x,y)=>chartFunctions.trafficSeries(data,"download",t=>x*t/1000,v=>v*y,0);
    const {segments,points}=draw(.1,.001);
    assert.equal(segments.length,10*(values.length-1));
    const large=draw(20,10000);
    large.segments.forEach((s,i)=>s.forEach(([x,y],j)=>{
      assert.ok(Math.abs(segments[i][j][0]-x/200)<1e-10);
      assert.ok(Math.abs(segments[i][j][1]-y/1e7)<1e-10);
    }));
    for(let j=1;j<segments.length;j++){
      const [,,l,p]=segments[j-1],r=segments[j][1];
      const incoming=(p[1]-l[1])/(p[0]-l[0]),outgoing=(r[1]-p[1])/(r[0]-p[0]);
      assert.ok(Math.abs(incoming-outgoing)<1e-8);
      const d=p[1]-segments[j-1][0][1];
      if(d*(segments[j][3][1]-p[1])>0)assert.ok(incoming*d>0);
      else if(j===segments.length/2)assert.ok(Math.abs(incoming)<1e-8);
    }
    const at=x=>chartFunctions.trafficCurveValue(points,segments,x);
    for(let i=0;i<=1000;i++){
      const x=points.at(-1)[0]*i/1000;
      assert.ok(Math.abs(at(x)-at(points.at(-1)[0]-x))<1e-8);
    }
  }
});

test("uneven ramps and isolated spikes track the full Gaussian including both feet",()=>{
  for(const values of [[5,8,130,6,62,38,49,58,70,26,121,72,30,119,110,22],
    [0,0,0,100,0,0,0],[2,2,3,26,2,4,10,1,0,135,8,1,2]]){
    const points=values.map((v,i)=>[i,v]),segments=chartFunctions.sampleSegments(points);
    const span=Math.max(...values)-Math.min(...values);
    for(let j=0;j<=128*(values.length-1);j++){
      const x=j/128;
      let sum=0,total=0;
      for(const [t,value] of points){
        const weight=Math.exp(-2.5*(x-t)**2);
        sum+=value*weight;
        total+=weight;
      }
      const actual=chartFunctions.trafficCurveValue(points,segments,x);
      assert.ok(Math.abs(actual-sum/total)<.0055*span,`Gaussian shape changed at ${x}`);
    }
  }
});

test("the visible trend includes a displaced crest even before the raw peak enters",()=>{
  const points=[[0,90],[5,100],[10,0]],segments=chartFunctions.sampleSegments(points);
  const bounds=chartFunctions.trafficCurveBounds(points,segments,0,4.99);
  const ys=Array.from({length:5000},(_,j)=>chartFunctions.trafficCurveValue(points,segments,4.99*j/4999));
  assert.ok(bounds.max>94 && bounds.max<100);
  assert.ok(Math.abs(bounds.max-Math.max(...ys))<1e-5);
});

test("a high baseline cannot turn a rounded peak into a sharp corner",()=>{
  const wave=[0,4,13,5,0,8,0];
  const draw=base=>chartFunctions.sampleSegments(wave.map((v,i)=>[i*5,base+v]));
  const original=draw(0),raised=draw(500);
  raised.forEach((s,i)=>s.forEach(([x,y],j)=>{
    assert.equal(x,original[i][j][0]);
    assert.ok(Math.abs(y-500-original[i][j][1])<1e-10);
  }));
  // At 5% of a sampling interval the stroke should still hug the peak.
  const near=chartFunctions.trafficCurveValue([],raised,10.25);
  const peak=513-.0730405180272468*17;
  assert.ok(near>peak-8*.03 && near<peak);
});

test("the foot blends into a flat line with continuous slope and curvature",()=>{
  function derivatives([x,y],[a,b],[c,d]){
    const slope=(b-y)/(a-x);
    return [slope,2*(d-y-slope*(c-x))/(3*(a-x)**2)];
  }
  for(const period of [.25,2.5,5,10,20]){
    const points=[0,0,100,0,0,8,20,5,0].map((y,i)=>[i*period,y]);
    const segments=chartFunctions.sampleSegments(points);
    for(let j=1;j<segments.length;j++){
      const a=segments[j-1],b=segments[j];
      const before=derivatives(a[3],a[2],a[1]),after=derivatives(...b);
      for(let k=0;k<2;k++)assert.ok(Math.abs(before[k]-after[k])<1e-6);
    }
    const at=x=>chartFunctions.trafficCurveValue(points,segments,x);
    for(let j=0;j<=200;j++){
      const t=j/200;
      assert.ok(Math.abs(at(period*(1+t))-at(period*(3-t)))<1e-6);
    }
    const w=.7*period;
    assert.ok(Math.abs(at(period-w))<1e-9);
    assert.ok(Math.abs(at(period)-7.30405180272468)<1e-6);
    assert.ok(Math.abs(at(2*period)-85.39189639455)<1e-6);
  }
});
