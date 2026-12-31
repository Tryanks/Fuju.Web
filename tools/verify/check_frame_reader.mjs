// Applies the frames DomPaintSinkTests.FramesForThePageReaderAreWrittenOut wrote (artifacts/frame-fixtures) with the
// page's own frame reader, loaded from src/Tryanks.Fuju.Web/js/fuju_domweb.core.js into a minimal DOM: every frame must
// be read to its end without an error; a frame cut short must be refused, logged once, and followed by refusals until a
// frame that starts with a reset; and the last (full) frame must leave one element per drawing operation the C# side
// counted, each path clip clipping by a clipPath of its own. Run after the unit tests:
//
//   node tools/verify/check_frame_reader.mjs
//
// Exits non-zero on the first difference, and when the fixtures are missing.

import fs from 'node:fs';
import path from 'node:path';
import vm from 'node:vm';
import { fileURLToPath } from 'node:url';

const root = path.resolve(path.dirname(fileURLToPath(import.meta.url)), '..', '..');
const fixtures = path.join(root, 'artifacts', 'frame-fixtures');
const libPath = path.join(root, 'src', 'Tryanks.Fuju.Web', 'js', 'fuju_domweb.core.js');

function fail(message) {
  console.error('FRAME_READER_FAIL ' + message);
  process.exit(1);
}

if (!fs.existsSync(path.join(fixtures, 'expect.json'))) fail('no fixtures in ' + fixtures + ': run the unit tests first');
const expect = JSON.parse(fs.readFileSync(path.join(fixtures, 'expect.json'), 'utf8'));

// ---- A DOM with what the reader touches ----

class FakeStyle {
  constructor() { this.cssText = ''; }
}

// A 2D context that keeps the current map, what it last filled with and the names of what it was told to draw.
function fakeContext(canvas) {
  const stack = [];
  const multiply = (m, n) => ({
    a: m.a * n.a + m.c * n.b, b: m.b * n.a + m.d * n.b, c: m.a * n.c + m.c * n.d, d: m.b * n.c + m.d * n.d,
    e: m.a * n.e + m.c * n.f + m.e, f: m.b * n.e + m.d * n.f + m.f,
  });
  const of = (a, b, c, d, e, f) => ({ a, b, c, d, e, f });
  const c = {
    canvas, operations: [],
    translate(x, y) { c.transform(1, 0, 0, 1, x, y); },
    save() { stack.push(c.map); },
    restore() { c.map = stack.pop(); },
    clip() {},
    measureText() { return { width: 1 }; },
    fillText() {},
    strokeText() {},
    getImageData(x, y, width, height) { return new ImageData(new Uint8ClampedArray(width * height * 4), width, height); },
    map: of(1, 0, 0, 1, 0, 0), drawn: [],
    setTransform(...m) {
      if (!m.every(Number.isFinite)) throw new Error('setTransform ' + m);
      c.map = of(...m);
    },
    transform(...m) { c.map = multiply(c.map, of(...m)); },
    scale(x, y) { c.map = multiply(c.map, of(x, 0, 0, y, 0, 0)); },
    getTransform() { return c.map; },
    clearRect() { c.drawn = []; },
    fillRect(...box) {
      if (!box.every(Number.isFinite)) throw new Error('fillRect ' + box);
      c.drawn.push(c.fillStyle);
    },
    fill() { c.drawn.push('fill'); },
    stroke() { c.drawn.push('stroke'); },
    setLineDash() {},
    putImageData() {},
    drawImage(source, ...box) {
      if (!box.every(Number.isFinite)) throw new Error('drawImage ' + box);
      c.operations.push(c.globalCompositeOperation);
      c.drawn.push(source);
    },
    createLinearGradient(...line) { return { ...c.createConicGradient(), kind: 'linear', line }; },
    createRadialGradient(...circles) { return { ...c.createConicGradient(), kind: 'radial', circles }; },
    createConicGradient() {
      const stops = [];
      return {
        kind: 'conic', stops,
        addColorStop(at, css) {
          if (!(at >= 0 && at <= 1) || (stops.length && at < stops[stops.length - 1][0])) throw new Error('Color stop at ' + at);
          stops.push([at, css]);
        },
      };
    },
  };
  return c;
}

class FakeElement {
  constructor(tag, ns) {
    this.tagName = tag.toUpperCase();
    this.namespaceURI = ns || null;
    this.children = [];
    this.parentNode = null;
    this.style = new FakeStyle();
    this.attributes = new Map();
    this.className = '';
    this._text = '';
    this.width = 300;
    this.height = 150;
  }
  get firstChild() { return this.children[0] || null; }
  get lastElementChild() { return this.children[this.children.length - 1] || null; }
  get isConnected() {
    let e = this;
    while (e.parentNode) e = e.parentNode;
    return e === document.body;
  }
  get textContent() { return this._text + this.children.map((c) => c.textContent).join(''); }
  set textContent(v) { this.children = []; this._text = String(v); }
  get lang() { return this.attributes.get('lang') || ''; }
  set lang(v) { this.attributes.set('lang', String(v)); }
  setAttribute(n, v) { this.attributes.set(n, String(v)); if (n === 'class') this.className = String(v); }
  getAttribute(n) { return this.attributes.has(n) ? this.attributes.get(n) : null; }
  hasAttribute(n) { return this.attributes.has(n); }
  removeAttribute(n) { this.attributes.delete(n); }
  detach(child) {
    const i = this.children.indexOf(child);
    if (i >= 0) this.children.splice(i, 1);
    child.parentNode = null;
  }
  appendChild(c) {
    if (c.parentNode) c.parentNode.detach(c);
    this.children.push(c);
    c.parentNode = this;
    return c;
  }
  insertBefore(c, ref) {
    if (c.parentNode) c.parentNode.detach(c);
    const i = this.children.indexOf(ref);
    if (i < 0) throw new Error('insertBefore: reference is not a child');
    this.children.splice(i, 0, c);
    c.parentNode = this;
    return c;
  }
  replaceChild(c, old) {
    const i = this.children.indexOf(old);
    if (i < 0) throw new Error('replaceChild: not a child');
    if (c.parentNode) c.parentNode.detach(c);
    const j = this.children.indexOf(old);
    this.children[j] = c;
    old.parentNode = null;
    c.parentNode = this;
    return old;
  }
  replaceChildren(...nodes) {
    for (const c of this.children) c.parentNode = null;
    this.children = [];
    for (const n of nodes) this.appendChild(n);
  }
  remove() { if (this.parentNode) this.parentNode.detach(this); }
  getBoundingClientRect() { return { left: 0, top: 0, right: 0, bottom: 0, width: 0, height: 0 }; }
  getContext() { return this.context || (this.context = fakeContext(this)); }
  descendants(out = []) {
    for (const c of this.children) { out.push(c); c.descendants(out); }
    return out;
  }
  querySelectorAll(selector) {
    const [tag, cls] = selector.includes('.') ? selector.split('.') : [selector, null];
    return this.descendants().filter((e) =>
      (!tag || e.tagName === tag.toUpperCase()) && (!cls || (e.className || '').split(' ').includes(cls)));
  }
  querySelector(selector) { return this.querySelectorAll(selector)[0] || null; }
}

const document = {
  body: new FakeElement('body'),
  activeElement: null,
  title: '',
  createElement: (tag) => new FakeElement(tag),
  createElementNS: (ns, tag) => new FakeElement(tag, ns),
  hasFocus: () => false,
};

class ImageData {
  constructor(data, width, height) {
    if (data.length !== width * height * 4) throw new Error('ImageData size');
    this.data = data;
    this.width = width;
    this.height = height;
  }
}

// ---- The library ----

let library = null;
const context = {
  addToLibrary: (obj) => { library = obj; },
  document,
  window: { devicePixelRatio: 1 },
  navigator: { language: 'en' },
  CSS: { supports: () => true },
  getComputedStyle: () => ({ width: '0px' }),
  ImageData,
  Path2D: class Path2D { rect() {} roundRect() {} },
  console,
  queueMicrotask,
  performance: { now: () => 0 },
};
vm.createContext(context);
vm.runInContext(fs.readFileSync(libPath, 'utf8'), context, { filename: libPath });
if (!library || !library.$FujuDomWeb) fail('the library did not register $FujuDomWeb');
const FujuDomWeb = library.$FujuDomWeb;
context.FujuDomWeb = FujuDomWeb;

const surface = new FakeElement('div');
surface.className = 'fuju-surface';
document.body.appendChild(surface);

// ---- The frames ----

const errors = [];
context.console = { ...console, error: (...args) => errors.push(args.join(' ')) };
const w = { id: 1, metrics: { cssWidth: 480, cssHeight: 360 }, closed: false, surface, nodes: new Map([[0, surface]]), bitmaps: new Map(), glyphImages: new Map() };
FujuDomWeb.windows.set(w.id, w);

// Each frame is read from a buffer of its own, its operations after some bytes that are not the frame's, as a socket's
// message holds them.
const opsAt = 13;
function load(name) {
  return {
    name,
    ops: fs.readFileSync(path.join(fixtures, name + '.ops')),
    strings: fs.readFileSync(path.join(fixtures, name + '.strings')),
  };
}
function place(frame, opsLength) {
  const bytes = new Uint8Array(opsAt + opsLength);
  bytes.set(frame.ops.subarray(0, opsLength), opsAt);
  const chars = new Uint16Array(frame.strings.length / 2);
  new Uint8Array(chars.buffer).set(frame.strings);
  return [bytes, opsAt, opsLength, chars];
}
function apply(frame, opsLength = frame.ops.length) {
  return FujuDomWeb.applyFrame(w.id, ...place(frame, opsLength));
}

const frames = [];
for (let i = 0; i < expect.frames; i++) frames.push(load(String(i).padStart(3, '0')));
if (frames.length < 3 || frames[0].ops[0] !== FujuDomWeb.OP_RESET || frames[1].ops[0] === FujuDomWeb.OP_RESET) {
  fail('expected a full frame, then one that is not');
}

// Every frame reads to its end, in order, and one of them keeps the content of nodes that only hold a change.
let keptFrames = 0;
for (const frame of frames) {
  try {
    FujuDomWeb.readFrame(w, ...place(frame, frame.ops.length));
  } catch (e) {
    fail('frame ' + frame.name + ': ' + (e && e.stack ? e.stack : e));
  }
  if (surface.__fujuFrameStats.kept > 0) keptFrames++;
}
if (keptFrames === 0) fail('no frame kept a node');

// A frame cut short fails once, is logged once, and leaves every frame refused until one that starts with a reset.
if (apply(frames[0]) !== true) fail('the full frame was refused');
const truncated = Math.max(1, frames[1].ops.length - 3);
if (apply(frames[1], truncated) !== false) fail('a truncated frame was accepted');
if (!w.needsReset) fail('a failed frame did not mark the window for a reset');
if (apply(frames[1]) !== false) fail('a frame without a reset was accepted after a failure');
if (apply(frames[1], truncated) !== false) fail('a truncated frame was accepted');
if (errors.length !== 1) fail('expected one logged error, got ' + errors.length + ': ' + errors.join(' | '));
for (let i = 2; i < frames.length; i++) {
  if (frames[i].ops[0] === FujuDomWeb.OP_RESET && apply(frames[i]) !== true) fail('frame ' + frames[i].name + ' (a reset) was refused');
}
if (w.needsReset) fail('the window still waits for a reset');
const last = frames[frames.length - 1];
if (last.ops[0] !== FujuDomWeb.OP_RESET) fail('the last frame is not a full frame');

const count = (selector) => surface.querySelectorAll(selector).length;
const found = {
  text: count('span.fuju-text'),
  glyphImage: count('canvas.fuju-glyph-image'),
  svg: count('svg.fuju-svg'),
  pathCanvas: count('canvas.fuju-path-canvas'),
  transform: count('div.fuju-transform'),
  image: count('canvas.fuju-image'),
  quad: count('div.fuju-quad'),
  shadow: count('div.fuju-shadow'),
  clip: count('div.fuju-clip'),
  clipPath: count('div.fuju-clip-path'),
  layer: count('div.fuju-layer'),
  node: count('div.fuju-node'),
};
for (const [key, value] of Object.entries(found)) {
  if (value !== expect[key]) fail(key + ': the page has ' + value + ' elements, the sink drew ' + expect[key]);
}
// Each path clip clips by the clipPath its first child holds, whose path has data, and holds what it clips after it.
const clipIds = new Set();
for (const el of surface.querySelectorAll('div.fuju-clip-path')) {
  const svg = el.children[0];
  const clipPath = svg && svg.tagName === 'SVG' ? svg.children[0] : null;
  const id = clipPath && clipPath.tagName === 'CLIPPATH' ? clipPath.getAttribute('id') : null;
  if (!id || clipIds.has(id)) fail('a path clip without a clipPath of its own: ' + id);
  clipIds.add(id);
  if (clipPath.getAttribute('clipPathUnits') !== 'userSpaceOnUse') fail('clipPath ' + id + ' is not in the element\'s units');
  if (!el.style.cssText.includes('clip-path:url(#' + id + ')')) fail('a path clip does not clip by its clipPath ' + id);
  if (!clipPath.children.length) fail('clipPath ' + id + ' has no path');
  for (const pathEl of clipPath.children) {
    if (!pathEl.getAttribute('d') || !/^(nonzero|evenodd)$/.test(pathEl.getAttribute('clip-rule') || '')) {
      fail('clipPath ' + id + ' has a path without data or rule');
    }
  }
  if (el.children.length < 2) fail('path clip ' + id + ' holds nothing');
}
if (![...clipIds].length || !surface.querySelectorAll('path').some((p) => p.getAttribute('clip-rule') === 'evenodd')) {
  fail('no path clip by the even-odd rule');
}
if (!surface.querySelectorAll('clipPath').some((e) => e.children.length === 2)) fail('no path clip to the union of two layers');
// The paints, strokes, blends and maps of DomPaintSinkTests.PaintPainter, as the page sets them.
const paths = surface.querySelectorAll('svg.fuju-svg').flatMap((e) => e.querySelectorAll('path'));
const must = (ok, what) => { if (!ok) fail('no ' + what); };
must(surface.querySelectorAll('div.fuju-transform').some((e) => /^matrix\(0\.86\d*,0\.5,-0\.5,0\.86\d*,10,5\)$/.test(e.style.transform)), 'element with the affine map');
must(paths.some((e) => e.getAttribute('stroke-dasharray') === '2 0.5' && e.getAttribute('stroke-dashoffset') === '1'), 'dashed stroke');
must(surface.querySelectorAll('svg.fuju-svg').some((e) => e.style.filter === 'blur(6px)'), 'blurred path');
must(surface.querySelectorAll('radialGradient').some((e) => e.getAttribute('fx') === '0.5' && Number(e.getAttribute('fr')) > 0), 'focal gradient');
for (const mode of ['multiply', 'plus-lighter']) {
  must(surface.querySelectorAll('div.fuju-layer').some((e) => e.style.mixBlendMode === mode), mode + ' layer');
}
must(surface.querySelectorAll('span.fuju-text').some((e) => e.style.color === 'transparent' && /^2px /.test(e.style.webkitTextStroke || '') &&
  e.style.fontFeatureSettings === '"liga" 0'), 'stroked text');
// A bitmap's pixels draw every element that shows it, an image brush's canvas among them.
for (const id of [...w.bitmaps.keys()]) FujuDomWeb.uploadBitmap(w.id, id, 2, 2, new Uint8Array(16).fill(255));
const fade = surface.querySelectorAll('canvas.fuju-glyph-image').map((e) => e.getContext('2d').drawn.at(-1))
  .find((g) => g && g.kind === 'linear');
must(fade && fade.line[0] > 30 && fade.line[2] === 48 && fade.stops.length === 2, 'moving gradient on a glyph mask');
const painted = surface.querySelectorAll('canvas.fuju-path-canvas').map((e) => e.getContext('2d').drawn[1]);
const conic = painted.find((e) => e && e.kind === 'conic');
// From 90 to 270 degrees, red to blue, and the stops' colours outside.
must(conic && JSON.stringify(conic.stops.map((s) => s[0])) === '[0,0.25,0.75,1]' && conic.stops[0][1] === conic.stops[1][1] &&
  conic.stops[2][1] === conic.stops[3][1], 'sweep gradient');
// A 20 by 20 square of a picture of 2 by 2 pixels, each 5 wide, and a pixel round it: 5 pixels and more each way.
must(painted.some((e) => e && e.tagName === 'CANVAS' && e.width >= 6 && e.width <= 10 && e.height === e.width), 'image brush');

const output = surface.__fujuOutput;
must(output && output.parentNode === surface, 'surface compositor');
const operations = output.getContext('2d').operations;
must(operations.includes('source-in') && operations.includes('copy'), 'alpha and hard mix compositing');
must(operations.includes('destination-in') && operations.includes('lighter'), 'layered path clip on the compositor\'s canvas');
must(w.composites.hidden.size > 0 && w.composites.depth === 0, 'balanced layer buffers');
const hidden = [...w.composites.hidden];
w.operators.clear();
FujuDomWeb.composeLayers(w);
must(!output.parentNode && hidden.every((el) => !el.style.visibility), 'ordinary DOM painting restored after the last operator');

console.log('FRAME_READER_PASS frames=' + expect.frames + ' kept-frames=' + keptFrames + ' failure-recovery=ok ' + JSON.stringify(found));
