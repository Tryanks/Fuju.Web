// The WebAssembly page's side of Tryanks.Fuju.Web: an Emscripten JavaScript library linked into dotnet.native.js beside
// fuju_domweb.core.js. Each function the application imports (Interop/Browser.cs) reads its arguments from the module's
// memory and calls the core.

addToLibrary({
  // The WebAssembly module's memory: where the page reads what the application passes and stages what it reports.
  $FujuDomWebHeap: {
    scratch: 0,
    scratchChars: 0,
    channel: null,
    noChars: new Uint16Array(0),

    text(pointer, length) {
      return length > 0 ? FujuDomWeb.utf16(HEAPU16, pointer >> 1, length) : '';
    },

    writeStrings(strings) {
      let total = 0;
      for (const s of strings) total += s.length;
      if (total > FujuDomWebHeap.scratchChars) {
        const pointer = FujuDomWeb.call(FujuDomWeb.SCRATCH, total);
        if (!pointer) return false;
        FujuDomWebHeap.scratch = pointer;
        FujuDomWebHeap.scratchChars = Math.max(total, FujuDomWebHeap.scratchChars * 2);
      }
      let index = FujuDomWebHeap.scratch >> 1;
      for (const s of strings) {
        for (let i = 0; i < s.length; i++) HEAPU16[index++] = s.charCodeAt(i);
      }
      return true;
    },

    writeBytes(bytes) {
      const neededChars = (bytes.length + 1) >> 1;
      if (neededChars > FujuDomWebHeap.scratchChars) {
        const pointer = FujuDomWeb.call(FujuDomWeb.SCRATCH, neededChars);
        if (!pointer) return false;
        FujuDomWebHeap.scratch = pointer;
        FujuDomWebHeap.scratchChars = Math.max(neededChars, FujuDomWebHeap.scratchChars * 2);
      }
      if (bytes.length > 0) HEAPU8.set(bytes, FujuDomWebHeap.scratch);
      return true;
    },
  },
  $FujuDomWebHeap__deps: ['$FujuDomWeb'],

  fuju_domweb_init__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_init: (callbacks, count, scratch, scratchChars) => {
    const functions = [];
    for (let i = 0; i < count; i++) {
      const pointer = HEAPU32[(callbacks >> 2) + i];
      functions.push({{{ makeDynCall('v', 'pointer') }}});
    }
    FujuDomWebHeap.scratch = scratch;
    FujuDomWebHeap.scratchChars = scratchChars;
    FujuDomWeb.port = {
      call: (slot, ...args) => functions[slot](...args),
      writeStrings: (strings) => FujuDomWebHeap.writeStrings(strings),
      writeBytes: (bytes) => FujuDomWebHeap.writeBytes(bytes),
    };
    FujuDomWebHeap.channel = new MessageChannel();
    FujuDomWebHeap.channel.port1.onmessage = () => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.POSTED));
    return FujuDomWeb.start();
  },

  fuju_domweb_window_create__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_create: (id, title, titleLength, width, height, flags, metrics) => FujuDomWeb.guard(() => {
    const m = FujuDomWeb.createWindow(id, FujuDomWebHeap.text(title, titleLength), width, height, flags);
    for (let i = 0; i < m.length; i++) HEAPF64[(metrics >> 3) + i] = m[i];
  }),

  fuju_domweb_window_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_destroy: (id) => FujuDomWeb.guard(() => FujuDomWeb.destroyWindow(id)),

  fuju_domweb_window_request_frame__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_request_frame: (id) => FujuDomWeb.requestFrame(id),

  fuju_domweb_window_request_frame_after__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_request_frame_after: (id, delayMs) => FujuDomWeb.requestFrameAfter(id, delayMs),

  fuju_domweb_window_viewport_rect__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_viewport_rect: (id, rectOut) => {
    const w = FujuDomWeb.windows.get(id);
    const out = rectOut >> 3;
    const vv = window.visualViewport;
    const vw = vv ? vv.width : window.innerWidth;
    const vh = vv ? vv.height : window.innerHeight;
    if (!w || !w.surface) {
      HEAPF64[out] = 0; HEAPF64[out + 1] = 0; HEAPF64[out + 2] = 0; HEAPF64[out + 3] = 0;
      HEAPF64[out + 4] = vw; HEAPF64[out + 5] = vh;
      return;
    }
    const r = w.surface.getBoundingClientRect();
    HEAPF64[out] = r.left;
    HEAPF64[out + 1] = r.top;
    HEAPF64[out + 2] = r.width;
    HEAPF64[out + 3] = r.height;
    HEAPF64[out + 4] = vw;
    HEAPF64[out + 5] = vh;
  },

  fuju_domweb_popup_create__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_create: (id, ownerId, left, top, width, height, zIndex, opaque, metrics) => FujuDomWeb.guard(() => {
    const element = document.createElement('div');
    element.className = 'fuju-popup';
    element.setAttribute('data-fuju-popup-id', String(id));
    element.style.cssText = 'position:fixed;left:' + left + 'px;top:' + top + 'px;width:' + width + 'px;height:' + height + 'px;' +
      'overflow:hidden;overflow:clip;visibility:hidden;z-index:' + (2000 + zIndex) + ';background:' + (opaque ? '#fff' : 'transparent') + ';';
    FujuDomWeb.layer().appendChild(element);
    const w = {
      id, ownerId, element, surface: null, closed: false, isPopup: true, cursor: 0,
      frameRequested: false, frameHandle: 0, delayTimer: 0, metrics: null,
    };
    FujuDomWeb.windows.set(id, w);
    FujuDomWeb.popups.set(id, w);
    FujuDomWeb.createSurface(w);
    const m = FujuDomWeb.measure(w, null);
    w.metrics = m;
    FujuDomWeb.watchScale(w);
    const out = metrics >> 3;
    HEAPF64[out] = m.cssWidth;
    HEAPF64[out + 1] = m.cssHeight;
    HEAPF64[out + 2] = m.pxWidth;
    HEAPF64[out + 3] = m.pxHeight;
    HEAPF64[out + 4] = m.dpr;
    HEAPF64[out + 5] = 0;
  }),

  fuju_domweb_popup_move__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_move: (id, left, top, width, height, metrics) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.popups.get(id);
    if (!w || w.closed) return;
    w.element.style.left = left + 'px';
    w.element.style.top = top + 'px';
    w.element.style.width = width + 'px';
    w.element.style.height = height + 'px';
    const m = FujuDomWeb.measure(w, null);
    w.metrics = m;
    const out = metrics >> 3;
    HEAPF64[out] = m.cssWidth;
    HEAPF64[out + 1] = m.cssHeight;
    HEAPF64[out + 2] = m.pxWidth;
    HEAPF64[out + 3] = m.pxHeight;
    HEAPF64[out + 4] = m.dpr;
    HEAPF64[out + 5] = 0;
  }),

  fuju_domweb_popup_show__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_show: (id) => {
    const w = FujuDomWeb.popups.get(id);
    if (w && !w.closed) w.element.style.visibility = 'visible';
  },

  fuju_domweb_popup_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_destroy: (id) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.popups.get(id) || FujuDomWeb.windows.get(id);
    if (!w) return;
    w.closed = true;
    if (w.delayTimer) { clearTimeout(w.delayTimer); w.delayTimer = 0; }
    if (w.frameHandle) cancelAnimationFrame(w.frameHandle);
    w.observer.disconnect();
    if (w.scaleQuery) w.scaleQuery.removeEventListener('change', w.onScale);
    if (w.bitmaps) w.bitmaps.clear();
    if (w.glyphImages) w.glyphImages.clear();
    w.element.remove();
    FujuDomWeb.popups.delete(id);
    FujuDomWeb.windows.delete(id);
  }),

  fuju_domweb_apply_frame__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_apply_frame: (surfaceId, opsPtr, opsLength, stringsPtr, stringChars) => FujuDomWeb.guard(() => {
    const chars = stringChars > 0 ? HEAPU16.subarray(stringsPtr >> 1, (stringsPtr >> 1) + stringChars) : FujuDomWebHeap.noChars;
    return FujuDomWeb.applyFrame(surfaceId, HEAPU8, opsPtr, opsLength, chars) ? 1 : 0;
  }),

  fuju_domweb_bitmap_upload__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_bitmap_upload: (surfaceId, bitmapId, width, height, pixelsPtr, byteLen) => FujuDomWeb.guard(() =>
    FujuDomWeb.uploadBitmap(surfaceId, bitmapId, width, height, HEAPU8.subarray(pixelsPtr, pixelsPtr + Math.max(0, byteLen)))),

  fuju_domweb_textfield_create__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_create: (id, surfaceId, rootWindowId) => FujuDomWeb.guard(() => {
    const f = {
      id,
      surfaceId,
      rootWindowId,
      isMultiline: false,
      el: null,
      value: '',
      selStart: 0,
      selEnd: 0,
      composing: false,
      suppressFocus: false,
      suppressSelection: false,
      pendingFocus: false,
      focused: false,
      disposed: false,
      a11yAttrs: null,
      a11yKey: null,
      a11yFocused: false,
    };
    f.el = FujuDomWeb.createFieldElement(f, false);
    FujuDomWeb.fields.set(id, f);
  }),

  fuju_domweb_textfield_update__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_update: (id, valuesPtr, fontSize, lineHeight, familyPtr, familyLen, langPtr, langLen) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f || f.disposed) return;
    const vi = valuesPtr >> 2;
    const purpose = HEAP32[vi];
    const flags = HEAP32[vi + 1];
    const lengthLimit = HEAP32[vi + 2];
    const weight = HEAP32[vi + 3];
    const fgRgba = HEAPU32[vi + 4];
    const selRgba = HEAPU32[vi + 5];
    const caretRgba = HEAPU32[vi + 6];
    const alignment = HEAP32[vi + 7];
    const isMultiline = (flags & 1) !== 0;
    const wrapsLines = (flags & 2) !== 0;
    const isReadOnly = (flags & 4) !== 0;
    const isEnabled = (flags & 8) !== 0;
    const isRtl = (flags & 16) !== 0;
    const italic = (flags & 32) !== 0;
    const synBold = (flags & 64) !== 0;
    const synItalic = (flags & 128) !== 0;

    if (isMultiline !== f.isMultiline) {
      const oldEl = f.el;
      const wasFocused = document.activeElement === oldEl;
      const [a, c] = oldEl ? FujuDomWeb.getFieldSelection(oldEl) : [f.selStart, f.selEnd];
      f.isMultiline = isMultiline;
      const newEl = FujuDomWeb.createFieldElement(f, isMultiline);
      FujuDomWeb.applyFieldA11yToElement(f, newEl);
      f.el = newEl;
      if (oldEl && oldEl.parentNode) oldEl.parentNode.replaceChild(newEl, oldEl);
      if (wasFocused) {
        f.suppressFocus = true;
        f.suppressSelection = true;
        newEl.focus({ preventScroll: true });
        FujuDomWeb.setFieldSelectionDom(newEl, a, c);
        f.suppressSelection = false;
        f.suppressFocus = false;
      }
    }

    const el = f.el;
    FujuDomWeb.applyFieldPurpose(el, purpose);
    if (isMultiline) {
      el.wrap = wrapsLines ? 'soft' : 'off';
      FujuDomWeb.setStyle(el, 'whiteSpace', wrapsLines ? 'pre-wrap' : 'pre');
    }
    el.readOnly = isReadOnly;
    if (!isEnabled) FujuDomWeb.handFocusToWindow(f);
    el.disabled = !isEnabled;
    if (lengthLimit > 0) el.maxLength = lengthLimit;
    else if (el.hasAttribute('maxlength')) el.removeAttribute('maxlength');
    el.dir = isRtl ? 'rtl' : 'ltr';

    const cssFamily = familyLen > 0 ? FujuDomWebHeap.text(familyPtr, familyLen) : 'sans-serif';
    const lang = langLen > 0 ? FujuDomWebHeap.text(langPtr, langLen) : '';
    if (lang) {
      if (el.lang !== lang) el.lang = lang;
    } else if (el.hasAttribute('lang')) {
      el.removeAttribute('lang');
    }

    FujuDomWeb.setStyle(el, 'fontFamily', cssFamily);
    FujuDomWeb.setStyle(el, 'fontSize', fontSize + 'px');
    FujuDomWeb.setStyle(el, 'lineHeight', (lineHeight > 0 ? lineHeight : fontSize * 1.33) + 'px');
    FujuDomWeb.setStyle(el, 'fontWeight', String(weight));
    FujuDomWeb.setStyle(el, 'fontStyle', italic ? 'italic' : 'normal');
    const syn = (synBold && synItalic) ? 'weight style' : synBold ? 'weight' : synItalic ? 'style' : 'none';
    FujuDomWeb.setStyle(el, 'fontSynthesis', syn);
    FujuDomWeb.setStyle(el, 'color', FujuDomWeb.rgbaUintCss(fgRgba));
    FujuDomWeb.setStyle(el, 'caretColor', FujuDomWeb.rgbaUintCss(caretRgba));
    FujuDomWeb.setStyle(el, 'textAlign', alignment === 1 ? 'center' : alignment === 2 ? 'right' : alignment === 3 ? 'justify' : 'start');
    FujuDomWeb.updateFieldSelectionStyle(id, FujuDomWeb.rgbaUintCss(selRgba));
  }),

  fuju_domweb_textfield_set_text__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_text: (id, textPtr, length) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f || f.disposed || !f.el) return;
    const text = FujuDomWebHeap.text(textPtr, length);
    // Text set by the core ends a composition, and the core needs no report of it: the browser's is ended by taking
    // the focus away and giving it back, and what the browser commits as it ends is replaced by the text, not reported.
    const refocus = f.composing && document.activeElement === f.el;
    if (f.composing) FujuDomWeb.handFocusToWindow(f);
    f.composing = false;
    f.value = text;
    if (f.el.value !== text) {
      f.suppressSelection = true;
      f.el.value = text;
      f.suppressSelection = false;
    }
    if (refocus) {
      f.suppressFocus = true;
      f.suppressSelection = true;
      try {
        f.el.focus({ preventScroll: true });
        FujuDomWeb.setFieldSelectionDom(f.el, f.selStart, f.selEnd);
      } finally {
        f.suppressSelection = false;
        f.suppressFocus = false;
      }
    }
  }),

  fuju_domweb_textfield_set_selection__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_selection: (id, anchor, caret) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f || f.disposed || !f.el) return;
    f.selStart = anchor;
    f.selEnd = caret;
    if (f.el.isConnected) {
      f.suppressSelection = true;
      FujuDomWeb.setFieldSelectionDom(f.el, anchor, caret);
      f.suppressSelection = false;
    }
  }),

  fuju_domweb_textfield_set_focused__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_focused: (id, focused) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f || f.disposed || !f.el) return;
    f.focused = focused !== 0;
    if (focused) {
      if (!f.el.isConnected) {
        f.pendingFocus = true;
        return;
      }
      f.pendingFocus = false;
      if (document.activeElement !== f.el) {
        f.suppressFocus = true;
        f.suppressSelection = true;
        f.el.focus({ preventScroll: true });
        FujuDomWeb.setFieldSelectionDom(f.el, f.selStart, f.selEnd);
        f.suppressSelection = false;
        f.suppressFocus = false;
      }
    } else {
      f.pendingFocus = false;
      FujuDomWeb.handFocusToWindow(f);
    }
  }),

  fuju_domweb_textfield_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_destroy: (id) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f) return;
    FujuDomWeb.handFocusToWindow(f);
    f.disposed = true;
    f.pendingFocus = false;
    FujuDomWeb.fields.delete(id);
    FujuDomWeb.updateFieldSelectionStyle(id, null);
    if (f.el && f.el.parentNode) f.el.remove();
    f.el = null;
  }),

  fuju_domweb_storage_get__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_storage_get: (keyPtr, keyLen) => {
    try {
      const val = globalThis.localStorage ? globalThis.localStorage.getItem(FujuDomWebHeap.text(keyPtr, keyLen)) : null;
      if (val === null) return -1;
      if (!FujuDomWeb.writeStrings(val)) return -1;
      return val.length;
    } catch (_) {
      return -1;
    }
  },

  fuju_domweb_storage_set__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_storage_set: (keyPtr, keyLen, valPtr, valLen) => {
    try {
      if (globalThis.localStorage) globalThis.localStorage.setItem(FujuDomWebHeap.text(keyPtr, keyLen), FujuDomWebHeap.text(valPtr, valLen));
    } catch (_) { }
  },

  fuju_domweb_storage_remove__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_storage_remove: (keyPtr, keyLen) => {
    try {
      if (globalThis.localStorage) globalThis.localStorage.removeItem(FujuDomWebHeap.text(keyPtr, keyLen));
    } catch (_) { }
  },

  fuju_domweb_a11y_sync__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_a11y_sync: (id, jsonPtr, jsonLen) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || w.closed) return;
    FujuDomWeb.a11ySync(w, JSON.parse(FujuDomWebHeap.text(jsonPtr, jsonLen)));
  }),

  fuju_domweb_a11y_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_a11y_destroy: (id) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (w) FujuDomWeb.a11yDestroy(w);
  }),

  fuju_domweb_window_set_title__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_set_title: (id, title, titleLength) => FujuDomWeb.setTitle(id, FujuDomWebHeap.text(title, titleLength)),

  fuju_domweb_window_set_state__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_set_state: (id, state) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || w.closed) return;
    const host = FujuDomWeb.hostElement();
    const full = FujuDomWeb.isFullScreen();
    let change = null;
    if (w.main && state === 3 && !full) {
      change = host.requestFullscreen ? () => host.requestFullscreen()
        : host.webkitRequestFullscreen ? () => host.webkitRequestFullscreen() : null;
    } else if (w.main && state !== 3 && full) {
      change = document.exitFullscreen ? () => document.exitFullscreen()
        : document.webkitExitFullscreen ? () => document.webkitExitFullscreen() : null;
    }
    if (!change) {
      FujuDomWeb.reportState(w);
      return;
    }
    try {
      const done = change();
      if (done && done.catch) done.catch(() => FujuDomWeb.reportState(w));
    } catch {
      FujuDomWeb.reportState(w);
    }
  }),

  fuju_domweb_window_set_cursor__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_set_cursor: (id, shape) => FujuDomWeb.setCursor(id, shape),

  fuju_domweb_window_set_text_input__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_window_set_text_input: (id, active, purpose, x, y, width, height) => FujuDomWeb.guard(() =>
    FujuDomWeb.setTextInput(id, active, purpose, x, y, width, height)),

  fuju_domweb_post_wake__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_post_wake: () => FujuDomWebHeap.channel.port2.postMessage(0),

  fuju_domweb_clipboard_write__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_clipboard_write: (request, text, length) => {
    const value = FujuDomWebHeap.text(text, length);
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(value).then(() => FujuDomWeb.clipboardResult(request, 2, ''), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    return FujuDomWeb.copyCommand(value, null);
  },

  fuju_domweb_clipboard_write_html__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_clipboard_write_html: (request, text, length, html, htmlLength) => {
    const value = FujuDomWebHeap.text(text, length);
    const markup = FujuDomWebHeap.text(html, htmlLength);
    if (navigator.clipboard && navigator.clipboard.write && globalThis.ClipboardItem) {
      const item = new ClipboardItem({
        'text/plain': new Blob([value], { type: 'text/plain' }),
        'text/html': new Blob([markup], { type: 'text/html' }),
      });
      navigator.clipboard.write([item]).then(() => FujuDomWeb.clipboardResult(request, 2, ''), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(value).then(() => FujuDomWeb.clipboardResult(request, 2, ''), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    return FujuDomWeb.copyCommand(value, markup);
  },

  fuju_domweb_clipboard_read__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_clipboard_read: (request) => {
    if (navigator.clipboard && navigator.clipboard.readText) {
      navigator.clipboard.readText().then((text) => FujuDomWeb.clipboardResult(request, 1, text), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    if (!FujuDomWeb.keyDispatching || FujuDomWeb.pendingRead >= 0) return -1;
    FujuDomWeb.pendingRead = request;
    FujuDomWeb.keyKeepsDefault = true;
    return 0;
  },

  fuju_domweb_open_uri__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_open_uri: (uri, length) => {
    const url = FujuDomWebHeap.text(uri, length);
    try {
      const scheme = url.slice(0, url.indexOf(':') + 1).toLowerCase();
      if (scheme === 'javascript:') return 0;
      if (scheme === 'http:' || scheme === 'https:') {
        window.open(url, '_blank', 'noopener,noreferrer');
        return 1;
      }
      let frame = FujuDomWeb.uriFrame;
      if (!frame || !frame.isConnected) {
        frame = FujuDomWeb.uriFrame = document.createElement('iframe');
        frame.setAttribute('aria-hidden', 'true');
        frame.tabIndex = -1;
        frame.style.cssText = 'position:absolute;width:0;height:0;border:0;visibility:hidden;';
        document.body.appendChild(frame);
      }
      frame.src = url;
      return 1;
    } catch (_) {
      return 0;
    }
  },

  fuju_domweb_report_exit__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_report_exit: (kind, code, message, messageLength) => {
    const host = FujuDomWeb.hostElement();
    host.removeAttribute('data-fuju-loading');
    const detail = { code, message: FujuDomWebHeap.text(message, messageLength) };
    host.setAttribute(kind === 0 ? 'data-fuju-exited' : 'data-fuju-failed', '');
    host.dispatchEvent(new CustomEvent(kind === 0 ? 'fuju:exit' : 'fuju:error', { bubbles: true, detail }));
  },

  fuju_domweb_appearance__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_appearance: (values) => {
    const q = (query) => globalThis.matchMedia && matchMedia(query).matches;
    const forced = q('(forced-colors: active)');
    let flags = 0;
    if (q('(prefers-color-scheme: dark)')) flags |= 1;
    if (q('(prefers-contrast: more)') || forced) flags |= 2;
    if (forced) flags |= 4;
    if (q('(prefers-reduced-motion: reduce)')) flags |= 8;
    if (!FujuDomWeb.probe) {
      FujuDomWeb.probe = document.createElement('span');
      FujuDomWeb.probe.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden;visibility:hidden;';
      FujuDomWeb.probe.setAttribute('aria-hidden', 'true');
    }
    const probe = FujuDomWeb.probe;
    if (!probe.isConnected) document.body.appendChild(probe);
    const colour = (keyword, out) => {
      probe.style.color = '';
      probe.style.color = keyword;
      if (!probe.style.color) return false;
      const m = /rgba?\(([^)]*)\)/.exec(getComputedStyle(probe).color);
      if (!m) return false;
      const parts = m[1].split(/[\s,\/]+/).filter((p) => p.length > 0).map(Number);
      const o = (values >> 3) + out;
      HEAPF64[o] = parts[0] / 255;
      HEAPF64[o + 1] = parts[1] / 255;
      HEAPF64[o + 2] = parts[2] / 255;
      HEAPF64[o + 3] = parts.length > 3 ? parts[3] : 1;
      return true;
    };
    if (colour('AccentColor', 1)) flags |= 16;
    const palette = ['Canvas', 'CanvasText', 'ButtonFace', 'ButtonText', 'Highlight', 'HighlightText', 'GrayText', 'LinkText'];
    for (let i = 0; i < palette.length; i++) colour(palette[i], 5 + i * 4);
    HEAPF64[values >> 3] = flags;
  },

  fuju_domweb_observe_appearance__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_observe_appearance: (observe) => {
    if (!FujuDomWeb.appearanceQueries) {
      FujuDomWeb.appearanceQueries = ['(prefers-color-scheme: dark)', '(prefers-contrast: more)', '(forced-colors: active)',
        '(prefers-reduced-motion: reduce)'].map((query) => matchMedia(query));
      FujuDomWeb.onAppearance = () => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.APPEARANCE));
    }
    for (const query of FujuDomWeb.appearanceQueries) {
      query.removeEventListener('change', FujuDomWeb.onAppearance);
      if (observe) query.addEventListener('change', FujuDomWeb.onAppearance);
    }
  },

  fuju_domweb_fetch_bytes__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_fetch_bytes: (request, urlPtr, urlLength) => {
    const url = FujuDomWebHeap.text(urlPtr, urlLength);
    fetch(url).then(
      async (response) => {
        if (!response.ok) {
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FETCH, request, response.status, 0));
          return;
        }
        const bytes = new Uint8Array(await response.arrayBuffer());
        FujuDomWeb.deliver(() => {
          if (!FujuDomWeb.writeBytes(bytes)) {
            FujuDomWeb.call(FujuDomWeb.FETCH, request, -2, 0);
            return;
          }
          FujuDomWeb.call(FujuDomWeb.FETCH, request, 0, bytes.length);
        });
      },
      () => {
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FETCH, request, -1, 0));
      });
  },

  fuju_domweb_font_register__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_font_register: (request, familyPtr, familyLen, dataPtr, dataLen, isVariable, minWeight, maxWeight, weight, italic) => {
    FujuDomWeb.registerFont(FujuDomWebHeap.text(familyPtr, familyLen), HEAPU8.slice(dataPtr, dataPtr + dataLen), isVariable, minWeight, maxWeight, weight, italic)
      .then((status) => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FONT, request, status)));
  },

  fuju_domweb_image_info__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_image_info: (request, dataPtr, length) => {
    const copy = HEAPU8.slice(dataPtr, dataPtr + length);
    FujuDomWeb.decodeImage(request, copy, false, 0, 0).catch((e) => FujuDomWeb.imageError(request, e && e.message ? e.message : e));
  },

  fuju_domweb_image_decode__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_image_decode: (request, dataPtr, length, desiredWidth, desiredHeight) => {
    const copy = HEAPU8.slice(dataPtr, dataPtr + length);
    FujuDomWeb.decodeImage(request, copy, true, desiredWidth, desiredHeight).catch((e) => FujuDomWeb.imageError(request, e && e.message ? e.message : e));
  },

  fuju_domweb_text_measure__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_text_measure: (text, length, family, familyLength, language, languageLength, weight, italic, rtl, size, out) => {
    const ctx = FujuDomWeb.textContext(FujuDomWebHeap.text(family, familyLength), FujuDomWebHeap.text(language, languageLength), weight, italic, rtl, size);
    const m = ctx.measureText(FujuDomWebHeap.text(text, length));
    const ascent = m.fontBoundingBoxAscent, descent = m.fontBoundingBoxDescent;
    HEAPF64.set([m.width, ascent >= 0 ? ascent : size * 0.8, descent >= 0 ? descent : size * 0.2,
      m.actualBoundingBoxLeft, m.actualBoundingBoxRight, m.actualBoundingBoxAscent, m.actualBoundingBoxDescent], out >> 3);
  },

  fuju_domweb_text_draw__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_text_draw: (text, length, family, familyLength, language, languageLength, weight, italic, rtl, size, x, y, width, height, pixels) => {
    const ctx = FujuDomWeb.textContext(FujuDomWebHeap.text(family, familyLength), FujuDomWebHeap.text(language, languageLength), weight, italic, rtl, size);
    const canvas = ctx.canvas;
    if (canvas.width < width || canvas.height < height) {
      canvas.width = Math.max(canvas.width, width);
      canvas.height = Math.max(canvas.height, height);
      FujuDomWeb.textFont = null;
      FujuDomWeb.textContext(FujuDomWebHeap.text(family, familyLength), FujuDomWebHeap.text(language, languageLength), weight, italic, rtl, size);
    }
    ctx.clearRect(0, 0, width, height);
    ctx.fillText(FujuDomWebHeap.text(text, length), x, y);
    HEAPU8.set(ctx.getImageData(0, 0, width, height).data, pixels);
  },

  fuju_domweb_file_features__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_features: () =>
    (typeof globalThis.showOpenFilePicker === 'function' ? 1 : 0) |
    (typeof globalThis.showSaveFilePicker === 'function' ? 2 : 0) |
    (typeof globalThis.showDirectoryPicker === 'function' ? 4 : 0),

  fuju_domweb_file_pick__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_pick: (request, kind, multiple, options, optionsLength, accept, acceptLength, startIn) => FujuDomWeb.guard(() => {
    FujuDomWeb.fileRequests.add(request);
    const refused = () => {
      console.warn('A file picker opens only while the page handles a click or a key press; this one was asked for at another time.');
      FujuDomWeb.fileResult(request, 1);
    };
    if (navigator.userActivation && !navigator.userActivation.isActive) {
      refused();
      return;
    }
    const picker = kind === 0 ? globalThis.showOpenFilePicker : kind === 1 ? globalThis.showSaveFilePicker : globalThis.showDirectoryPicker;
    if (typeof picker === 'function') {
      let shown;
      try {
        const o = JSON.parse(FujuDomWebHeap.text(options, optionsLength));
        const start = startIn ? FujuDomWeb.files.get(startIn) : null;
        if (start && start.kind) o.startIn = start;
        shown = picker.call(globalThis, o);
      } catch (e) {
        shown = Promise.reject(e);
      }
      shown.then(
        (chosen) => FujuDomWeb.fileItems(request, Array.isArray(chosen) ? chosen : [chosen]),
        (e) => {
          if (e && e.name === 'AbortError') FujuDomWeb.fileResult(request, 1);
          else if (e && e.name === 'SecurityError') refused();
          else FujuDomWeb.fileError(request, e);
        });
      return;
    }
    if (kind !== 0) {
      FujuDomWeb.fileResult(request, 1);
      return;
    }
    const input = document.createElement('input');
    input.type = 'file';
    input.multiple = multiple !== 0;
    const types = FujuDomWebHeap.text(accept, acceptLength);
    if (types) input.accept = types;
    input.tabIndex = -1;
    input.setAttribute('aria-hidden', 'true');
    input.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;opacity:0;pointer-events:none;';
    let answered = false;
    const answer = (files) => {
      if (answered) return;
      answered = true;
      input.remove();
      if (files && files.length > 0) FujuDomWeb.fileItems(request, Array.from(files));
      else FujuDomWeb.fileResult(request, 1);
    };
    input.addEventListener('change', () => answer(input.files));
    input.addEventListener('cancel', () => answer(null));
    document.body.appendChild(input);
    input.click();
  }),

  fuju_domweb_file_cancel__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_cancel: (request) => {
    FujuDomWeb.fileRequests.delete(request);
  },

  fuju_domweb_file_release__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_release: (id) => {
    const value = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    if (value && value.stream) value.chain.then(() => value.stream.close()).catch(() => value.stream.abort().catch(() => {}));
  },

  fuju_domweb_file_read__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_read: (request, id) => FujuDomWeb.fileTask(request, async () => {
    let file = FujuDomWeb.files.get(id);
    if (file && file.kind === 'file') {
      await FujuDomWeb.permit(file, 'read');
      file = await file.getFile();
    }
    if (!(file instanceof Blob)) throw new DOMException('The file is no longer available.', 'NotFoundError');
    const bytes = new Uint8Array(await file.arrayBuffer());
    FujuDomWeb.fileResult(request, 0, () => ({ handle: FujuDomWeb.keepFile(bytes), number: bytes.length }));
  }),

  fuju_domweb_file_take__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_take: (id, destination, length) => {
    const bytes = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    if (bytes instanceof Uint8Array) HEAPU8.set(bytes.subarray(0, length), destination);
  },

  fuju_domweb_file_write_open__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_write_open: (request, id) => FujuDomWeb.fileTask(request, async () => {
    const handle = FujuDomWeb.fileHandle(id, 'file');
    await FujuDomWeb.permit(handle, 'readwrite');
    const stream = await handle.createWritable();
    FujuDomWeb.fileResult(request, 0, () => ({ handle: FujuDomWeb.keepFile({ stream, chain: Promise.resolve() }) }),
      () => stream.abort().catch(() => {}));
  }),

  fuju_domweb_writable_write__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_writable_write: (request, id, data, length) => {
    const w = FujuDomWeb.files.get(id);
    if (!w || !w.stream) {
      FujuDomWeb.fileSettle(request, Promise.reject(new DOMException('The file is closed.', 'InvalidStateError')));
      return;
    }
    const chunk = HEAPU8.slice(data, data + length);
    w.chain = w.chain.then(() => w.stream.write(chunk));
    FujuDomWeb.fileSettle(request, w.chain);
  },

  fuju_domweb_writable_flush__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_writable_flush: (request, id) => {
    const w = FujuDomWeb.files.get(id);
    FujuDomWeb.fileSettle(request, w && w.stream ? w.chain : Promise.resolve());
  },

  fuju_domweb_writable_close__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_writable_close: (request, id) => {
    const w = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    if (!w || !w.stream) {
      FujuDomWeb.fileSettle(request, Promise.resolve());
      return;
    }
    FujuDomWeb.fileSettle(request, w.chain.then(() => w.stream.close(), (e) => {
      w.stream.abort().catch(() => {});
      throw e;
    }));
  },

  fuju_domweb_folder_list__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_folder_list: (request, id) => FujuDomWeb.fileTask(request, async () => {
    const folder = FujuDomWeb.fileHandle(id, 'directory');
    await FujuDomWeb.permit(folder, 'read');
    const entries = [];
    for await (const entry of folder.values()) entries.push(entry);
    FujuDomWeb.fileItems(request, entries);
  }),

  fuju_domweb_folder_create_file__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_folder_create_file: (request, id, name, nameLength) => FujuDomWeb.fileTask(request, async () => {
    const folder = FujuDomWeb.fileHandle(id, 'directory');
    const fileName = FujuDomWebHeap.text(name, nameLength);
    await FujuDomWeb.permit(folder, 'readwrite');
    FujuDomWeb.fileItems(request, [await folder.getFileHandle(fileName, { create: true })]);
  }),

  fuju_domweb_file_remember__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_remember: (id, key, keyLength, database, databaseLength) => {
    const handle = FujuDomWeb.files.get(id);
    if (!handle || !handle.kind || !globalThis.indexedDB) return 0;
    const k = FujuDomWebHeap.text(key, keyLength);
    FujuDomWeb.openFileDatabase(FujuDomWebHeap.text(database, databaseLength))
      .then((db) => FujuDomWeb.fileStore(db, 'readwrite', (store) => store.put(handle, k)))
      .catch((e) => console.warn('A file could not be remembered: ' + ((e && e.message) || e)));
    return 1;
  },

  fuju_domweb_file_restore__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_restore: (request, key, keyLength, database, databaseLength) => {
    FujuDomWeb.fileRequests.add(request);
    const k = FujuDomWebHeap.text(key, keyLength);
    const name = FujuDomWebHeap.text(database, databaseLength);
    (async () => {
      if (!globalThis.indexedDB) return null;
      const db = await FujuDomWeb.openFileDatabase(name);
      const handle = await FujuDomWeb.fileStore(db, 'readonly', (store) => store.get(k));
      if (!handle || !handle.kind) return null;
      const state = handle.queryPermission ? await handle.queryPermission({ mode: 'read' }) : 'granted';
      if (state === 'denied') return null;
      if (state === 'granted') {
        try {
          if (handle.kind === 'file') await handle.getFile();
          else for await (const _ of handle.keys()) break;
        } catch (e) {
          if (e && e.name === 'NotFoundError') return null;
        }
      }
      return handle;
    })().then(
      (handle) => (handle ? FujuDomWeb.fileItems(request, [handle]) : FujuDomWeb.fileResult(request, 1)),
      () => FujuDomWeb.fileResult(request, 1));
  },

  fuju_domweb_file_download__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_download: (name, nameLength, data, length) => FujuDomWeb.guard(() => {
    const url = URL.createObjectURL(new Blob([HEAPU8.slice(data, data + length)], { type: 'application/octet-stream' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = FujuDomWebHeap.text(name, nameLength);
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  }),

  fuju_domweb_log__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_log: (level, text, length) => {
    const message = FujuDomWebHeap.text(text, length);
    if (level >= 2) console.error(message);
    else if (level === 1) console.warn(message);
    else console.log(message);
  },
});
