// The page side of a Fuju application that a desktop application serves to the browser (Tryanks.Fuju.Web's
// RemoteBrowserServer): connects to the application over a WebSocket, applies what it sends with the page's core
// (fuju_domweb.core.js, loaded before this as a plain script) and sends the page's input back. The messages are those of
// Remote/RemoteProtocol.cs.
//
// The host element (id="fuju") carries the state as in a WebAssembly page: data-fuju-loading until the first frame has
// been applied, data-fuju-exited (with the reason in .fuju-exited) once the connection has ended, and the events
// fuju:first-frame and fuju:exit. Reloading the page connects again and opens a new window.

(() => {
  'use strict';

  const VERSION = 1;

  // From the application.
  const WELCOME = 1, WINDOW_CREATE = 2, WINDOW_DESTROY = 3, REQUEST_FRAME = 4, FRAME = 5, BITMAP = 6, TITLE = 7, CURSOR = 8,
    TEXT_INPUT = 9, FONT = 10, BYE = 11, LOG = 12;
  const FRAME_HEADER = 16, BITMAP_HEADER = 20;

  // From the page.
  const HELLO = 1, CALLBACK = 2, FRAME_REFUSED = 3;

  // The longest string a callback carries (RemoteProtocol.MaxPageString).
  const MAX_STRING = 16384;

  const core = globalThis.FujuDomWeb;
  const host = core.hostElement();
  const token = host.getAttribute('data-fuju-token') || new URLSearchParams(location.search).get('t') || '';
  let socket = null;
  let staged = [];
  let ended = false;
  let firstFrame = false;

  // ---- To the application ----

  function send(buffer) {
    if (socket && socket.readyState === WebSocket.OPEN) socket.send(buffer);
  }

  function sendCallback(slot, args, strings) {
    let size = 3 + args.length * 8 + 1;
    for (const s of strings) size += 4 + Math.min(s.length, MAX_STRING) * 2;
    const dv = new DataView(new ArrayBuffer(size));
    dv.setUint8(0, CALLBACK);
    dv.setUint8(1, slot);
    dv.setUint8(2, args.length);
    let p = 3;
    for (const a of args) {
      const n = Number(a);
      dv.setFloat64(p, Number.isFinite(n) ? n : 0, true);
      p += 8;
    }
    dv.setUint8(p++, strings.length);
    for (const s of strings) {
      const length = Math.min(s.length, MAX_STRING);
      dv.setUint32(p, length, true);
      p += 4;
      for (let i = 0; i < length; i++, p += 2) dv.setUint16(p, s.charCodeAt(i), true);
    }
    send(dv.buffer);
  }

  // The application answers no key synchronously, so the page decides which keys' own actions it prevents: those that
  // would move the page's focus out of the window or edit the hidden input that takes text, where Fuju acts on the key
  // itself (Tab, Enter, deleting, moving the caret, undo). Never during a composition.
  const PREVENTED = new Set(['Tab', 'Enter', 'NumpadEnter', 'Backspace', 'Delete', 'ArrowLeft', 'ArrowRight', 'ArrowUp', 'ArrowDown',
    'Home', 'End', 'PageUp', 'PageDown']);
  function keyPrevented(code, key, modifiers) {
    if (key === 'Process' || key === 'Dead') return false;
    if (PREVENTED.has(code) || PREVENTED.has(key)) return true;
    const primary = core.isApple() ? (modifiers & 8) !== 0 : (modifiers & 2) !== 0;
    return primary && (code === 'KeyZ' || code === 'KeyY');
  }

  core.port = {
    call(slot, ...args) {
      const strings = staged;
      staged = [];
      sendCallback(slot, args, strings);
      if (slot === core.RESIZE) reportViewport(args[0]);
      return slot === core.KEY && strings.length === 2 && keyPrevented(strings[0], strings[1], args[4]) ? 1 : 0;
    },
    writeStrings(strings) {
      staged = strings.slice();
      return true;
    },
    writeBytes() {
      return false;
    },
  };

  // ---- From the application, applied in order; registering a face holds what follows until the page has it ----

  const queue = [];
  let pumping = false;

  async function pump() {
    pumping = true;
    while (queue.length > 0 && !ended) {
      const message = queue.shift();
      try {
        const wait = handle(message);
        if (wait) await wait;
      } catch (e) {
        console.error('Fuju: a message from the application could not be applied.', e);
      }
    }
    pumping = false;
  }

  function readString(dv, at) {
    const length = dv.getUint16(at, true);
    let s = '';
    for (let i = 0; i < length; i++) s += String.fromCharCode(dv.getUint16(at + 2 + i * 2, true));
    return [s, at + 2 + length * 2];
  }

  function readFace(dv, at) {
    let family, url;
    [family, at] = readString(dv, at);
    [url, at] = readString(dv, at);
    const isVariable = dv.getUint8(at) !== 0;
    const minWeight = dv.getFloat32(at + 1, true), maxWeight = dv.getFloat32(at + 5, true);
    const weight = dv.getUint16(at + 9, true), italic = dv.getUint8(at + 11) !== 0;
    const status = core.registerFont(family, new URL(url, location.href).href, isVariable, minWeight, maxWeight, weight, italic)
      .then((s) => { if (s !== 0) console.warn('Fuju: the face ' + family + ' could not be registered.'); });
    return [status, at + 12];
  }

  function handle(buffer) {
    const dv = new DataView(buffer);
    const kind = dv.getUint8(0);
    switch (kind) {
    case WELCOME: {
      const count = dv.getUint16(3, true);
      const faces = [];
      let at = 5;
      for (let i = 0; i < count; i++) {
        let face;
        [face, at] = readFace(dv, at);
        faces.push(face);
      }
      return Promise.all(faces);
    }
    case FONT:
      return readFace(dv, 1)[0];
    case WINDOW_CREATE: {
      const id = dv.getInt32(1, true), flags = dv.getUint8(5);
      const width = dv.getFloat32(6, true), height = dv.getFloat32(10, true);
      const [title] = readString(dv, 14);
      const m = core.guard(() => core.createWindow(id, title, width, height, flags));
      core.deliver(() => core.call(core.RESIZE, id, m[0], m[1], m[2], m[3], m[4]));
      if (m[5]) core.deliver(() => core.call(core.FOCUS, id, 1));
      return null;
    }
    case WINDOW_DESTROY:
      core.guard(() => core.destroyWindow(dv.getInt32(1, true)));
      return null;
    case REQUEST_FRAME: {
      const id = dv.getInt32(1, true), delay = dv.getFloat32(5, true);
      if (delay > 0) core.requestFrameAfter(id, delay);
      else core.requestFrame(id);
      return null;
    }
    case FRAME: {
      const surface = dv.getInt32(4, true), opsLength = dv.getInt32(8, true), stringChars = dv.getInt32(12, true);
      const stringsAt = (FRAME_HEADER + opsLength + 1) & ~1;
      if (opsLength < 0 || stringChars < 0 || stringsAt + stringChars * 2 > buffer.byteLength) throw new Error('A frame shorter than it says');
      const applied = core.guard(() =>
        core.applyFrame(surface, new Uint8Array(buffer), FRAME_HEADER, opsLength, new Uint16Array(buffer, stringsAt, stringChars)));
      if (!applied) {
        const refusal = new DataView(new ArrayBuffer(5));
        refusal.setUint8(0, FRAME_REFUSED);
        refusal.setInt32(1, surface, true);
        send(refusal.buffer);
      } else if (!firstFrame) {
        firstFrame = true;
        host.removeAttribute('data-fuju-loading');
        host.dispatchEvent(new CustomEvent('fuju:first-frame', { bubbles: true, detail: { time: performance.now() } }));
      }
      return null;
    }
    case BITMAP: {
      const surface = dv.getInt32(4, true), bitmap = dv.getInt32(8, true);
      const width = dv.getInt32(12, true), height = dv.getInt32(16, true);
      if (width <= 0 || height <= 0 || BITMAP_HEADER + width * height * 4 > buffer.byteLength) throw new Error('A bitmap shorter than it says');
      core.guard(() => core.uploadBitmap(surface, bitmap, width, height, new Uint8Array(buffer, BITMAP_HEADER, width * height * 4)));
      return null;
    }
    case TITLE:
      core.setTitle(dv.getInt32(1, true), readString(dv, 5)[0]);
      return null;
    case CURSOR:
      core.setCursor(dv.getInt32(1, true), dv.getUint8(5));
      return null;
    case TEXT_INPUT:
      core.guard(() => core.setTextInput(dv.getInt32(1, true), dv.getUint8(5), dv.getUint8(6),
        dv.getFloat32(7, true), dv.getFloat32(11, true), dv.getFloat32(15, true), dv.getFloat32(19, true)));
      return null;
    case LOG: {
      const level = dv.getUint8(1), [text] = readString(dv, 2);
      if (level >= 3) console.error(text);
      else if (level === 1) console.warn(text);
      else console.log(text);
      return null;
    }
    case BYE:
      end(readString(dv, 1)[0]);
      return null;
    case POPUP_CREATE: case POPUP_MOVE: case POPUP_SHOW: case POPUP_DESTROY: case A11Y_SYNC: case A11Y_DESTROY:
      return handleSurface(kind, dv, buffer);
    default:
      throw new Error('A message of an unknown kind: ' + kind);
    }
  }

  // ---- Popups and the accessibility mirror (RemoteProtocol.cs, kinds 30 to 39 each way) ----
  //
  // A popup is placed by the application, which knows where its owner is because the page reports where each window's
  // surface is in the viewport (on creation, on a resize, when the viewport changes). The mirror is the window's
  // accessibility tree as JSON, reconciled by the core as in WebAssembly.

  const POPUP_CREATE = 30, POPUP_MOVE = 31, POPUP_SHOW = 32, POPUP_DESTROY = 33, A11Y_SYNC = 34, A11Y_DESTROY = 35;
  const WINDOW_VIEWPORT = 30;
  const utf16 = new TextDecoder('utf-16le');

  function reportViewport(id) {
    const w = core.windows.get(id);
    if (!w || w.closed || w.isPopup) return;
    const r = core.viewportRect(id);
    const dv = new DataView(new ArrayBuffer(1 + 4 + 6 * 8));
    dv.setUint8(0, WINDOW_VIEWPORT);
    dv.setInt32(1, id, true);
    for (let i = 0; i < 6; i++) dv.setFloat64(5 + i * 8, Number.isFinite(r[i]) ? r[i] : 0, true);
    send(dv.buffer);
  }

  let viewportPending = false;
  function viewportChanged() {
    if (viewportPending) return;
    viewportPending = true;
    requestAnimationFrame(() => {
      viewportPending = false;
      for (const id of core.windows.keys()) reportViewport(id);
    });
  }
  window.addEventListener('resize', viewportChanged);
  if (window.visualViewport) window.visualViewport.addEventListener('resize', viewportChanged);

  function handleSurface(kind, dv, buffer) {
    const id = dv.getInt32(1, true);
    switch (kind) {
    case POPUP_CREATE: {
      const ownerId = dv.getInt32(5, true);
      const left = dv.getFloat32(9, true), top = dv.getFloat32(13, true), width = dv.getFloat32(17, true), height = dv.getFloat32(21, true);
      const zIndex = dv.getInt32(25, true), opaque = dv.getUint8(29);
      const m = core.guard(() => core.createPopup(id, ownerId, left, top, width, height, zIndex, opaque));
      if (m) core.deliver(() => core.call(core.RESIZE, id, m[0], m[1], m[2], m[3], m[4]));
      break;
    }
    case POPUP_MOVE: {
      const m = core.guard(() => core.movePopup(id, dv.getFloat32(5, true), dv.getFloat32(9, true), dv.getFloat32(13, true), dv.getFloat32(17, true)));
      if (m) core.deliver(() => core.call(core.RESIZE, id, m[0], m[1], m[2], m[3], m[4]));
      break;
    }
    case POPUP_SHOW:
      core.showPopup(id);
      break;
    case POPUP_DESTROY:
      core.guard(() => core.destroyPopup(id));
      break;
    case A11Y_SYNC: {
      const units = dv.getInt32(5, true);
      if (units < 0 || 9 + units * 2 > buffer.byteLength) throw new Error('An accessibility tree shorter than it says');
      const w = core.windows.get(id);
      if (w && !w.closed && !w.isPopup) {
        const tree = JSON.parse(utf16.decode(new Uint8Array(buffer, 9, units * 2)));
        core.guard(() => core.a11ySync(w, tree));
      }
      break;
    }
    case A11Y_DESTROY: {
      const w = core.windows.get(id);
      if (w) core.guard(() => core.a11yDestroy(w));
      break;
    }
    }
    return null;
  }

  // ---- The connection ----

  function end(reason) {
    if (ended) return;
    ended = true;
    for (const id of Array.from(core.popups.keys())) core.guard(() => core.destroyPopup(id));
    for (const id of Array.from(core.windows.keys())) core.guard(() => core.destroyWindow(id));
    host.removeAttribute('data-fuju-loading');
    host.setAttribute('data-fuju-exited', '');
    const box = host.querySelector('.fuju-exited');
    if (box) box.textContent = (reason || 'The connection to the application ended.') + '\nReload the page to connect again.';
    host.dispatchEvent(new CustomEvent('fuju:exit', { bubbles: true, detail: { code: 0, message: reason || '' } }));
    if (socket && socket.readyState === WebSocket.OPEN) socket.close(1000);
  }

  function hello(flags) {
    const q = (query) => globalThis.matchMedia && matchMedia(query).matches;
    if (q('(prefers-color-scheme: dark)')) flags |= 16;
    if (q('(prefers-contrast: more)') || q('(forced-colors: active)')) flags |= 32;
    if (q('(prefers-reduced-motion: reduce)')) flags |= 64;
    const rect = host.getBoundingClientRect();
    const dpr = window.devicePixelRatio || 1;
    const dv = new DataView(new ArrayBuffer(1 + 2 + 4 + 5 * 8));
    dv.setUint8(0, HELLO);
    dv.setUint16(1, VERSION, true);
    dv.setUint32(3, flags, true);
    dv.setFloat64(7, rect.width, true);
    dv.setFloat64(15, rect.height, true);
    dv.setFloat64(23, Math.round(rect.width * dpr), true);
    dv.setFloat64(31, Math.round(rect.height * dpr), true);
    dv.setFloat64(39, dpr, true);
    return dv.buffer;
  }

  // The first frame is reported once it has been applied, not when the page asks for it.
  core.firstFrameReported = true;
  const flags = core.start();
  socket = new WebSocket(new URL('socket?t=' + encodeURIComponent(token), location.href).href.replace(/^http/, 'ws'));
  socket.binaryType = 'arraybuffer';
  socket.onopen = () => send(hello(flags));
  socket.onmessage = (e) => {
    if (!(e.data instanceof ArrayBuffer) || ended) return;
    queue.push(e.data);
    if (!pumping) pump();
  };
  socket.onclose = (e) => end(e.reason || null);
})();
