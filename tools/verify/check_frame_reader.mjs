// Applies the frames DomPaintSinkTests.FramesForThePageReaderAreWrittenOut wrote (artifacts/frame-fixtures) with the
// page's own frame reader, loaded from src/Tryanks.Fuju.Web/js/fuju_domweb.lib.js into a minimal DOM: every frame must
// be read to its end without an error, and the last (full) frame must leave one element per drawing operation the C#
// side counted. Run after the unit tests:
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
const libPath = path.join(root, 'src', 'Tryanks.Fuju.Web', 'js', 'fuju_domweb.lib.js');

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
  getContext() {
    return { putImageData() {}, drawImage() {}, clearRect() {}, fillRect() {} };
  }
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
const memory = new ArrayBuffer(64 * 1024 * 1024);
const context = {
  addToLibrary: (obj) => { library = obj; },
  document,
  window: { devicePixelRatio: 1 },
  navigator: { language: 'en' },
  CSS: { supports: () => true },
  ImageData,
  console,
  queueMicrotask,
  performance: { now: () => 0 },
  HEAPU8: new Uint8Array(memory),
  HEAPU16: new Uint16Array(memory),
  HEAP32: new Int32Array(memory),
  HEAPU32: new Uint32Array(memory),
};
vm.createContext(context);
const source = fs.readFileSync(libPath, 'utf8').replace(/\{\{\{[^}]*\}\}\}/g, '(() => 0)');
vm.runInContext(source, context, { filename: libPath });
if (!library || !library.$FujuDomWeb) fail('the library did not register $FujuDomWeb');
const FujuDomWeb = library.$FujuDomWeb;
context.FujuDomWeb = FujuDomWeb;

const surface = new FakeElement('div');
surface.className = 'fuju-surface';
document.body.appendChild(surface);
const w = { id: 1, surface, nodes: new Map([[0, surface]]), bitmaps: new Map(), glyphImages: new Map() };

// ---- The frames ----

const opsAt = 64;
for (let i = 0; i < expect.frames; i++) {
  const name = String(i).padStart(3, '0');
  const ops = fs.readFileSync(path.join(fixtures, name + '.ops'));
  const strings = fs.readFileSync(path.join(fixtures, name + '.strings'));
  const stringsAt = (opsAt + ops.length + 7) & ~7;
  if (stringsAt + strings.length > memory.byteLength) fail('frame ' + name + ' does not fit');
  context.HEAPU8.set(ops, opsAt);
  context.HEAPU8.set(strings, stringsAt);
  try {
    FujuDomWeb.readFrame(w, opsAt, ops.length, stringsAt, strings.length / 2);
  } catch (e) {
    fail('frame ' + name + ': ' + (e && e.stack ? e.stack : e));
  }
}

const count = (selector) => surface.querySelectorAll(selector).length;
const found = {
  text: count('span.fuju-text'),
  glyphImage: count('canvas.fuju-glyph-image'),
  svg: count('svg.fuju-svg'),
  image: count('canvas.fuju-image'),
  quad: count('div.fuju-quad'),
  shadow: count('div.fuju-shadow'),
  clip: count('div.fuju-clip'),
  layer: count('div.fuju-layer'),
  node: count('div.fuju-node'),
};
for (const [key, value] of Object.entries(found)) {
  if (value !== expect[key]) fail(key + ': the page has ' + value + ' elements, the sink drew ' + expect[key]);
}
console.log('FRAME_READER_PASS frames=' + expect.frames + ' ' + JSON.stringify(found));
