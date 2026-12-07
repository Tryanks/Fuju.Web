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
    if (core.isNativeFieldTarget(document.activeElement)) return fieldKeyPrevented(code, key);
    if (PREVENTED.has(code) || PREVENTED.has(key)) return true;
    const primary = core.isApple() ? (modifiers & 8) !== 0 : (modifiers & 2) !== 0;
    return primary && (code === 'KeyZ' || code === 'KeyY');
  }

  core.port = {
    call(slot, ...args) {
      const strings = staged;
      staged = [];
      if (slot === core.TEXT_FIELD) return reportField(args, strings);
      sendCallback(slot, args, strings);
      if (slot === core.RESIZE) reportViewport(args[0]);
      if (slot === core.KEY && args[1] === 0 && strings[0] === 'Tab') holdKeys();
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

  // ==== Native text fields (Remote/RemoteTextFields.cs, which says what the counts are for) ====

  const FIELD_CREATE = 20, FIELD_UPDATE = 21, FIELD_TEXT = 22, FIELD_SELECTION = 23, FIELD_FOCUS = 24, FIELD_DESTROY = 25,
    SYNCED = 26;
  const SYNC = 20; // from the page
  // The most edits of a field kept for the application to read; a text set on older ones keeps what the page holds.
  const FIELD_LOG = 512;
  let fieldReports = 0;     // the field reports sent, which number them
  let fieldFocusReport = 0; // the number of the last report of a field's focus
  // Per field: the texts the application has set, the text as reported, the edits it has not read yet (each with
  // what it removed, to be undone), the number of the field's last report and of the last edit no longer kept.
  const fieldStates = new Map();

  function newFieldState() {
    return { texts: 0, text: '', log: [], last: 0, lost: 0 };
  }

  function fieldState(id) {
    let s = fieldStates.get(id);
    if (!s) fieldStates.set(id, s = newFieldState());
    return s;
  }

  // Keys on a field act in the field without asking the application, which leaves its editing keys to it: only Tab,
  // which moves Fuju's focus, is kept from the browser.
  function fieldKeyPrevented(code, key) {
    return code === 'Tab' || key === 'Tab';
  }

  // A field's callback from the core: numbered and stamped with the texts set, each edit kept until the application
  // has read it; an insertion longer than a callback's string goes as several edits, never splitting a surrogate pair.
  function reportField(args, strings) {
    const [id, kind, a, b] = args;
    const s = fieldState(id);
    const send = (x, y, length, text) => {
      const number = ++fieldReports;
      if (kind === 2) fieldFocusReport = number;
      else s.last = number;
      sendCallback(core.TEXT_FIELD, [id, kind, x, y, length, number, s.texts], text === null ? [] : [text]);
      return number;
    };
    if (kind !== 0) {
      send(a, b, 0, null);
      return 0;
    }
    const inserted = strings[0] || '';
    let removed = s.text.slice(a, a + b), removedLength = b, at = a, from = 0;
    s.text = s.text.slice(0, a) + inserted + s.text.slice(a + b);
    do {
      let to = Math.min(inserted.length, from + MAX_STRING);
      if (to < inserted.length && to > from + 1 && (inserted.charCodeAt(to - 1) & 0xfc00) === 0xd800) to--;
      const piece = inserted.slice(from, to);
      s.log.push({ number: send(at, removedLength, piece.length, piece), start: at, removed, inserted: piece });
      if (s.log.length > FIELD_LOG) s.lost = s.log.shift().number;
      at += piece.length;
      removed = '';
      removedLength = 0;
      from = to;
    } while (from < inserted.length);
    return 0;
  }

  // Reports a field's callback the core queued while it was busy, stamped as it was made.
  function flushFieldReports() {
    while (core.queue.length > 0 && core.busy === 0) core.deliver(core.queue.shift());
  }

  // What the application has read needs no undoing.
  function fieldRead(s, seen) {
    while (s.log.length > 0 && s.log[0].number <= seen) s.log.shift();
  }

  // Where a position of the text before the replacement of [start, end) by `length` units is after it.
  function mapPosition(position, start, end, length) {
    return position < start ? position : position >= end ? position + length - (end - start) : start + length;
  }

  // Text the application set, its `texts`th, having read the page's reports up to `seen`. Edits of the field it had not
  // read stay: the page applies the application's change of the text it had (the part it replaced, moved past those
  // edits) to what it holds, and reports the result, and the selection, as the application's text changed. Setting the
  // text ends a composition: what was composed that the application had not read stays as typed text.
  function setFieldText(id, texts, seen, text) {
    flushFieldReports();
    const s = fieldState(id);
    fieldRead(s, seen);
    const unread = s.log, lost = seen < s.lost, unreadReports = s.last > seen;
    const f = core.fields.get(id);
    s.texts = texts;
    s.log = [];
    s.text = text;
    if (!unreadReports || !f || f.disposed || !f.el) {
      core.guard(() => core.setFieldText(id, text));
      return;
    }
    const held = f.el.value;
    let [anchor, caret] = core.getFieldSelection(f.el);
    let next = held;
    if (!lost) {
      let before = held;
      for (let i = unread.length - 1; i >= 0; i--) {
        const e = unread[i];
        before = before.slice(0, e.start) + e.removed + before.slice(e.start + e.inserted.length);
      }
      const common = Math.min(before.length, text.length);
      let prefix = 0, suffix = 0;
      while (prefix < common && before.charCodeAt(prefix) === text.charCodeAt(prefix)) prefix++;
      while (suffix < common - prefix && before.charCodeAt(before.length - 1 - suffix) === text.charCodeAt(text.length - 1 - suffix)) suffix++;
      const replacement = text.slice(prefix, text.length - suffix);
      // Letters typed where the replaced part starts or ends stay outside it.
      let start = prefix, end = before.length - suffix;
      for (const e of unread) {
        const removedEnd = e.start + e.removed.length, delta = e.inserted.length - e.removed.length;
        start = start < e.start ? start : start >= removedEnd ? start + delta : e.start + e.inserted.length;
        end = end <= e.start ? end : end >= removedEnd ? end + delta : e.start;
        if (end < start) end = start;
      }
      next = held.slice(0, start) + replacement + held.slice(end);
      anchor = mapPosition(anchor, start, end, replacement.length);
      caret = mapPosition(caret, start, end, replacement.length);
    }
    core.guard(() => {
      core.setFieldText(id, text);
      f.suppressSelection = true;
      if (f.el.value !== next) f.el.value = next;
      core.setFieldSelectionDom(f.el, anchor, caret);
      f.suppressSelection = false;
    });
    // The application's selection was of its text: the field's is reported, as is what it holds if that differs.
    f.selStart = f.selEnd = -1;
    if (f.value !== next) core.reportFieldDiff(f);
    else core.reportFieldSelection(f);
  }

  function readField(dv, buffer, kind) {
    const id = dv.getInt32(1, true);
    switch (kind) {
    case FIELD_CREATE:
      fieldStates.set(id, newFieldState());
      core.guard(() => core.createField(id, dv.getInt32(5, true), dv.getInt32(9, true)));
      return null;
    case FIELD_UPDATE: {
      const purpose = dv.getUint8(5), flags = dv.getUint16(6, true), lengthLimit = dv.getInt32(8, true), weight = dv.getUint16(12, true);
      const fg = dv.getUint32(14, true), selection = dv.getUint32(18, true), caretColor = dv.getUint32(22, true), alignment = dv.getUint8(26);
      const fontSize = dv.getFloat32(27, true), lineHeight = dv.getFloat32(31, true);
      const [family, at] = readString(dv, 35), [language] = readString(dv, at);
      core.guard(() => core.updateField(id, purpose, flags, lengthLimit, weight, fg, selection, caretColor, alignment, fontSize, lineHeight,
        family, language));
      return null;
    }
    case FIELD_TEXT: {
      const length = dv.getInt32(13, true);
      if (length < 0 || 17 + length * 2 > buffer.byteLength) throw new Error('A text shorter than it says');
      const units = new Uint16Array(buffer.slice(17, 17 + length * 2));
      let text = '';
      for (let i = 0; i < units.length; i += 8192) text += String.fromCharCode.apply(null, units.subarray(i, i + 8192));
      setFieldText(id, dv.getInt32(5, true), dv.getInt32(9, true), text);
      return null;
    }
    case FIELD_SELECTION: {
      const s = fieldState(id), seen = dv.getInt32(5, true);
      fieldRead(s, seen);
      // The user has moved the selection or edited since the application read the field: theirs stays.
      if (s.last <= seen) core.guard(() => core.setFieldSelection(id, dv.getInt32(9, true), dv.getInt32(13, true)));
      return null;
    }
    case FIELD_FOCUS: {
      const seen = dv.getInt32(5, true);
      fieldRead(fieldState(id), seen);
      // The user has moved the focus between fields since the application read it: theirs stays.
      if (fieldFocusReport <= seen) core.guard(() => core.setFieldFocused(id, dv.getUint8(9) !== 0));
      return null;
    }
    case FIELD_DESTROY:
      fieldStates.delete(id);
      core.guard(() => core.destroyField(id));
      return null;
    case SYNCED:
      // Out of the message's handling, where the core would queue the keys' callbacks until after the last of them.
      setTimeout(() => releaseKeys(id), 0);
      return null;
    default:
      throw new Error('A message of an unknown kind: ' + kind);
    }
  }

  // ---- Keys typed while the application moves the focus ----
  //
  // Tab moves Fuju's focus in the application, a round trip away; the page's focus follows when the application says
  // so. Keys typed in between would act where the page's focus still is (the field Tab left), so from Tab until the
  // application answers a sync sent after it (it has acted on the key and sent the focus it moved), for at most
  // HOLD_LIMIT, the page's keys are held, and then dispatched again where the focus is: to the field Fuju focused, or
  // to the element that has the page's focus. The page dispatches them as its own events, which the browser gives no
  // default action, so in a field the page applies a key's editing itself: a character, Backspace, Delete, and Enter in
  // a multiline field. A Tab among them holds the keys after it again.

  const HOLD_LIMIT = 1000;
  let hold = null;     // { number, keys: [{ type, init }], timer }
  let syncs = 0;       // the syncs sent, which number them
  let replaying = false;

  function holdKeys() {
    if (hold) return;
    const number = ++syncs;
    hold = { number, keys: [], timer: setTimeout(() => releaseKeys(number), HOLD_LIMIT) };
    const dv = new DataView(new ArrayBuffer(5));
    dv.setUint8(0, SYNC);
    dv.setInt32(1, number, true);
    send(dv.buffer);
  }

  function heldKey(e) {
    if (!hold || replaying || e.isComposing || e.keyCode === 229) return;
    e.preventDefault();
    e.stopImmediatePropagation();
    hold.keys.push({
      type: e.type,
      init: {
        key: e.key, code: e.code, location: e.location, repeat: e.repeat, shiftKey: e.shiftKey, ctrlKey: e.ctrlKey,
        altKey: e.altKey, metaKey: e.metaKey, bubbles: true, cancelable: true, composed: true,
      },
    });
  }
  window.addEventListener('keydown', heldKey, true);
  window.addEventListener('keyup', heldKey, true);

  function releaseKeys(number) {
    if (!hold || hold.number !== number) return;
    clearTimeout(hold.timer);
    const keys = hold.keys;
    hold = null;
    for (let i = 0; i < keys.length; i++) {
      if (hold) {
        hold.keys.push(...keys.slice(i));
        return;
      }
      // Not inside core.guard, which would queue the key's callback until after the loop, and a Tab's hold with it.
      replayKey(keys[i]);
    }
  }

  function replayKey(k) {
    let field = null;
    for (const f of core.fields.values()) {
      if (f.focused && !f.disposed && f.el && f.el.isConnected && document.activeElement === f.el) field = f;
    }
    const target = field ? field.el : (document.activeElement || document.body);
    const e = new KeyboardEvent(k.type, k.init);
    replaying = true;
    try {
      target.dispatchEvent(e);
    } finally {
      replaying = false;
    }
    if (k.type !== 'keydown' || e.defaultPrevented || !editable(target, field)) return;
    const { key, ctrlKey, metaKey } = k.init;
    if (!ctrlKey && !metaKey && Array.from(key).length === 1) document.execCommand('insertText', false, key);
    else if (key === 'Backspace') document.execCommand('delete');
    else if (key === 'Delete') document.execCommand('forwardDelete');
    else if (key === 'Enter' && target.tagName === 'TEXTAREA') document.execCommand('insertLineBreak');
  }

  // A field Fuju focused, or the input that takes the text of an editor Fuju draws; not a field Fuju has not focused.
  function editable(el, field) {
    if (!(el instanceof HTMLInputElement || el instanceof HTMLTextAreaElement) || el.readOnly || el.disabled) return false;
    return !!field || !core.isNativeFieldTarget(el);
  }

  // ==== End of native text fields ====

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
    if (kind >= FIELD_CREATE && kind <= 29) return readField(dv, buffer, kind);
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
