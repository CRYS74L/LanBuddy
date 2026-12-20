import { test } from "node:test";
import assert from "node:assert/strict";
import { TrafficChart, ChartHoverMotion, trafficCurveValue, ChartValueMotion, ChartTimeline, ChartSamplingClock } from "../src/LanBuddy.App/Web/chart.js";

// Exercise the production frame update and SVG transform with a controlled clock.
function fixture(t, duration, highPeak = [510, 540]) {
  let tick = 1000;
  t.mock.method(performance, "now", () => tick);
  const previous = { matchMedia: globalThis.matchMedia, getComputedStyle: globalThis.getComputedStyle };
  globalThis.matchMedia = () => ({ matches: duration === 0 });
  globalThis.getComputedStyle = () => ({ transitionDuration: `${duration}ms` });
  t.after(() => {
    for (const [name, value] of Object.entries(previous)) {
      if (value === undefined) delete globalThis[name]; else globalThis[name] = value;
    }
  });
  const node = () => ({ attributes: {}, getAttribute(key) { return this.attributes[key]; },
    setAttribute(key, value) { this.attributes[key] = value; } });
  const empty = {};
  const chart = Object.assign(Object.create(TrafficChart.prototype), {
    el: { clientWidth: 760, clientHeight: 220, querySelector: () => empty },
    range: 10, rangeControl: { querySelector: () => ({}) }, rangeMotion: new ChartValueMotion(10),
    presentationClock: new ChartTimeline(), samplingClock: new ChartSamplingClock(),
    seriesNodes: Object.fromEntries(["download", "upload"].map(direction => [direction,
      { line: node(), area: node(), fill: node() }])), seriesLayer: node(),
    clear() {}, drawAxes() {}, drawCursor() {},
  });
  const end = Date.parse("2026-11-01T00:00:00Z");
  const samples = Array.from({ length: 661 }, (_, i) => {
    const age = 660 - i;
    return { at: new Date(end - age * 1000).toISOString(), upload: age > 360 ? 0 : 9000,
      download: age >= highPeak[0] && age <= highPeak[1] ? 1_000_000 : age >= 160 && age <= 190 ? 50000 : 12000 };
  });
  const draw = (range, elapsed = 0) => {
    tick += elapsed;
    chart.update(samples, new Date(end + tick - 1000).toISOString(), range);
  };
  draw(10);
  return { chart, samples, draw, advance:ms=>{tick+=ms;} };
}

test("hover follows both SVG curves through a peak and keeps the measured tooltip",t=>{
  const {chart,advance}=fixture(t,220,[120,120]);
  const node=()=>({style:{},setAttribute(k,v){this[k]=v;}});
  const tip=Object.assign(node(),{offsetWidth:110,offsetHeight:75});
  const dots={".upload-point":node(),".download-point":node()};
  const group=Object.assign(node(),{querySelectorAll:()=>Object.values(dots),querySelector:k=>dots[k]??node()});
  chart.el.querySelector=k=>k==="output"?tip:group;
  chart.hoverMotion=new ChartHoverMotion();
  const render=()=>{
    TrafficChart.prototype.drawCursor.call(chart);
    const x=Number(group.transform.match(/translate\(([^ ]+)/)[1]);
    const seconds=(chart.start-chart.sampleOrigin+(x-chart.left)*(chart.end-chart.start)/(chart.right-chart.left))/1000;
    for(const dir of ["upload","download"]){
      const {points,segments}=chart.seriesNodes[dir].curve;
      const expected=chart.y(-1024*trafficCurveValue(points,segments,seconds));
      const dot=dots["."+dir+"-point"];
      assert.equal(dot.visibility,"visible");
      const y=Number(dot.transform.match(/translate\(0 ([^)]+)/)[1]);
      assert.ok(Math.abs(y-expected)<1e-6);
    }
    return x;
  };
  chart.cursor=chart.samples[540].time;
  const peak=render();
  assert.match(tip.innerHTML,/977/);
  chart.cursor=chart.samples[542].time;
  render();advance(50);
  const moving=render();
  advance(160);
  assert.ok(peak<moving&&moving<render());
});

function settled(chart) {
  assert.ok(Math.abs((chart.end - chart.start) / 60000 - chart.range) < 1e-9,
    "The horizontal viewport did not reach the selected range.");
  assert.ok(Math.abs(chart.max / chart.targetScale.max - 1) < 1e-9,
    `The slider finished with the vertical maximum still moving: ${chart.max}/${chart.targetScale.max}`);
  assert.ok(Math.abs(chart.min - chart.targetScale.min) < 1e-9,
    `The slider finished with the vertical minimum still moving: ${chart.min}/${chart.targetScale.min}`);
  const matrix = chart.seriesLayer.attributes.transform.match(/matrix\((.*)\)/)[1].split(" ").map(Number);
  const scaleY = (chart.bottom - chart.top) * 1024 / (chart.targetScale.max - chart.targetScale.min);
  assert.ok(Math.abs(matrix[3] / scaleY - 1) < 1e-9, "The actual SVG curve transform did not settle.");
}

for (const duration of [220, 480, 0]) {
  test(`range changes finish both axes within the ${duration}ms indicator transition`, t => {
    const { chart, samples, draw } = fixture(t, duration);
    for (const range of [5, 1, 10]) {
      const before = chart.max;
      draw(range);
      for (let elapsed = 10; elapsed <= duration; elapsed += 10) {
        draw(range, 10);
        assert.ok(chart.max >= chart.targetScale.max && chart.min <= chart.targetScale.min,
          "Range scaling clipped a currently visible peak or valley.");
        if (elapsed === duration / 2 && range < 10)
          assert.ok(chart.max < before && chart.max > chart.targetScale.max, "Vertical scaling skipped its intermediate frames.");
      }
      settled(chart);
      if (range < 10) assert.ok(chart.max < before / 2, "The fixture did not expose a large scale contraction.");
      const finished = [chart.max, chart.min];
      draw(range, 700);
      assert.deepEqual([chart.max, chart.min], finished, "The curve continued rising after the slider stopped.");
      assert.equal(chart.samples.length, samples.length);
      assert.equal(chart.samples[300].time, Date.parse(samples[300].at));
    }
  });
}

test("rapid range reversals keep the displayed vertical scale and finish at the new deadline", t => {
  const { chart, draw } = fixture(t, 480);
  draw(1); draw(1, 90);
  const before = [chart.max, chart.min];
  draw(5);
  assert.deepEqual([chart.max, chart.min], before, "Reversal jumped from the displayed scale.");
  for (let elapsed = 10; elapsed <= 480; elapsed += 10) draw(5, 10);
  settled(chart);
});

test("a peak leaving in the last frames cannot extend vertical scaling past the indicator deadline", t => {
  const { chart, draw } = fixture(t, 220, [312, 313]);
  draw(5);
  draw(5, 160);
  assert.ok(chart.targetScale.max > 500000, "The old peak left before the late-transition check.");
  for (let elapsed = 170; elapsed <= 220; elapsed += 10) draw(5, 10);
  settled(chart);
  assert.ok(chart.max < 60000, "The expired peak is still controlling the vertical scale.");
});

test("small waves enlarge gradually as a much taller peak scrolls off the left edge",t=>{
  const {chart,advance}=fixture(t,220);
  const origin=Date.parse("2026-01-01T01:00:00Z");
  for(const range of [1,5,10]){
    chart.reset();
    chart.range=range;chart.rangeMotion=new ChartValueMotion(range);
    const last=range*12+8;
    let input,first,finish,previous=0;
    for(let j=0;j<=960;j++){
      if(j%300===0)input=Array.from({length:last+1+j/300},(_,i)=>({
        at:new Date(origin+5000*(i-last)).toISOString(),intervalSeconds:5,
        upload:0,download:i===7?10000000:i>8&&i%2===0?100:0
      }));
      chart.update(input,new Date(origin+j*1000/60).toISOString(),range,5);
      const height=110/(chart.max-chart.min);
      if(height>=.1&&first==null)first=j;
      if(height>=.9&&finish==null)finish=j;
      assert.ok(chart.max>=chart.targetScale.max&&chart.min<=chart.targetScale.min);
      assert.ok(height-previous<.02,"Small peak jumped by more than 2% in a frame");
      previous=height;advance(1000/60);
    }
    assert.ok(finish-first>=60,"Most of the magnification took less than a second");
    settled(chart);
  }
});

test("vertical scale stays continuous when a measured peak enters or the final tail expires",t=>{
  const {chart,advance}=fixture(t,220);
  const now=Date.parse("2026-01-01T01:00:00Z");
  for(const kind of ["incoming","idle","plateau"]){
    chart.reset();
    chart.range=1;chart.rangeMotion=new ChartValueMotion(1);
    const data=Array.from({length:26},(_,i)=>({
      at:new Date(now-(kind==="incoming"?2800:1300)+(i-25)*5000).toISOString(),
      intervalSeconds:5, upload:kind==="plateau"?10000:0,
      download:kind==="incoming"?(i===24?100000:5000):
        kind==="idle"?(i===10?128:0):(i===10?100000:10000)
    }));
    let previous;
    for(let ms=0;ms<=3200;ms+=10){
      chart.update(data,new Date(now+ms).toISOString(),1,5);
      const span=chart.max-chart.min;
      if(previous)assert.ok(Math.abs(Math.log(span/previous))<.08,
        `${kind} scale jumped at ${ms}ms: ${previous} to ${span}`);
      if(kind==="incoming"&&ms>=1200)assert.ok(chart.max>=100000);
      if(kind==="plateau")assert.ok(chart.min<=10000&&chart.max>=10000);
      previous=span;
      advance(10);
    }
    settled(chart);
  }
});

test("rolling right edge reveals only immutable geometry, and stops at a real interruption", t => {
  const {chart,samples,advance}=fixture(t,220);
  const now=Date.parse(samples.at(-1).at);
  let input=samples;
  const draw=age=>chart.update(input,new Date(now+age).toISOString(),10,5);
  const line=chart.seriesNodes.download;
  let path=line.line.attributes.d,area=line.area.attributes.d;
  let end=chart.end;
  for(let i=1;i<=2000;i++){
    const age=i*10;
    advance(10);
    if(age%5000===0){
      input=[...input,{at:new Date(now+age).toISOString(),intervalSeconds:5,upload:0,download:age===5000?4_000_000:0}];
    }
    draw(age);
    if(age%5000===0){
      assert.ok(line.line.attributes.d.startsWith(path));
      path=line.line.attributes.d;
      area=line.area.attributes.d;
    }
    assert.equal(line.line.attributes.d,path);
    assert.equal(line.area.attributes.d,area);
    const last=line.curve.segments.at(-1)[3];
    assert.ok(chart.end>=end && chart.end<=chart.sampleOrigin+last[0]*1000);
    assert.ok(Math.abs(chart.end-end-10)<.001,"Steady sampling must advance at wall speed on every frame");
    end=chart.end;
    assert.equal(chart.samples.length,input.length);
    if(age===16000)assert.ok(chart.max>=4_000_000);
  }
  advance(12000);draw(32000);
  assert.ok(line.line.attributes.d.startsWith(path));
  assert.ok(line.curve.segments.at(-1)[3][1]===0);
  assert.ok(chart.x(chart.samples.at(-1).time)<chart.right);
});
