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
    const r = FujuDomWeb.viewportRect(id);
    for (let i = 0; i < r.length; i++) HEAPF64[(rectOut >> 3) + i] = r[i];
  },

  fuju_domweb_popup_create__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_create: (id, ownerId, left, top, width, height, zIndex, opaque, metrics) => FujuDomWeb.guard(() => {
    const m = FujuDomWeb.createPopup(id, ownerId, left, top, width, height, zIndex, opaque);
    for (let i = 0; i < m.length; i++) HEAPF64[(metrics >> 3) + i] = m[i];
    HEAPF64[(metrics >> 3) + 5] = 0;
  }),

  fuju_domweb_popup_move__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_move: (id, left, top, width, height, metrics) => FujuDomWeb.guard(() => {
    const m = FujuDomWeb.movePopup(id, left, top, width, height);
    if (!m) return;
    for (let i = 0; i < m.length; i++) HEAPF64[(metrics >> 3) + i] = m[i];
    HEAPF64[(metrics >> 3) + 5] = 0;
  }),

  fuju_domweb_popup_show__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_show: (id) => FujuDomWeb.showPopup(id),

  fuju_domweb_popup_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_popup_destroy: (id) => FujuDomWeb.guard(() => FujuDomWeb.destroyPopup(id)),

  fuju_domweb_apply_frame__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_apply_frame: (surfaceId, opsPtr, opsLength, stringsPtr, stringChars) => FujuDomWeb.guard(() => {
    const chars = stringChars > 0 ? HEAPU16.subarray(stringsPtr >> 1, (stringsPtr >> 1) + stringChars) : FujuDomWebHeap.noChars;
    return FujuDomWeb.applyFrame(surfaceId, HEAPU8, opsPtr, opsLength, chars) ? 1 : 0;
  }),

  fuju_domweb_bitmap_upload__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_bitmap_upload: (surfaceId, bitmapId, width, height, pixelsPtr, byteLen) => FujuDomWeb.guard(() =>
    FujuDomWeb.uploadBitmap(surfaceId, bitmapId, width, height, HEAPU8.subarray(pixelsPtr, pixelsPtr + Math.max(0, byteLen)))),

  fuju_domweb_textfield_create__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_create: (id, surfaceId, rootWindowId) => FujuDomWeb.guard(() => FujuDomWeb.createField(id, surfaceId, rootWindowId)),

  fuju_domweb_textfield_update__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_update: (id, valuesPtr, fontSize, lineHeight, familyPtr, familyLen, langPtr, langLen, letterSpacing, featuresPtr, featuresLen,
    variationsPtr, variationsLen) => FujuDomWeb.guard(() => {
    const vi = valuesPtr >> 2;
    FujuDomWeb.updateField(id, HEAP32[vi], HEAP32[vi + 1], HEAP32[vi + 2], HEAP32[vi + 3], HEAPU32[vi + 4], HEAPU32[vi + 5],
      HEAPU32[vi + 6], HEAP32[vi + 7], fontSize, lineHeight, FujuDomWebHeap.text(familyPtr, familyLen), FujuDomWebHeap.text(langPtr, langLen),
      letterSpacing, FujuDomWebHeap.text(featuresPtr, featuresLen), FujuDomWebHeap.text(variationsPtr, variationsLen));
  }),

  fuju_domweb_textfield_set_text__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_text: (id, textPtr, length) => FujuDomWeb.guard(() => FujuDomWeb.setFieldText(id, FujuDomWebHeap.text(textPtr, length))),

  fuju_domweb_textfield_set_selection__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_selection: (id, anchor, caret) => FujuDomWeb.guard(() => FujuDomWeb.setFieldSelection(id, anchor, caret)),

  fuju_domweb_textfield_set_focused__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_set_focused: (id, focused) => FujuDomWeb.guard(() => FujuDomWeb.setFieldFocused(id, focused !== 0)),

  fuju_domweb_textfield_destroy__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_textfield_destroy: (id) => FujuDomWeb.guard(() => FujuDomWeb.destroyField(id)),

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
    FujuDomWeb.forgetPaste();
    const value = FujuDomWebHeap.text(text, length);
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(value).then(() => FujuDomWeb.clipboardResult(request, 2, ''), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    return FujuDomWeb.copyCommand(value, null);
  },

  fuju_domweb_clipboard_write_html__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_clipboard_write_html: (request, text, length, html, htmlLength) => {
    FujuDomWeb.forgetPaste();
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
  fuju_domweb_clipboard_read: (request, kind) => {
    if (FujuDomWeb.keyDispatching && FujuDomWeb.pasteKey && !FujuDomWeb.isNativeFieldTarget(document.activeElement)) {
      (FujuDomWeb.pendingReads ||= []).push([request, kind]);
      FujuDomWeb.keyKeepsDefault = true;
      return 0;
    }
    FujuDomWeb.readClipboard(kind).then(
      (text) => FujuDomWeb.clipboardResult(request, text === null ? 0 : 1, text || ''),
      () => FujuDomWeb.clipboardResult(request, 0, ''));
    return 0;
  },

  // The files of a paste come only with its event: the browser's asynchronous clipboard gives none.
  fuju_domweb_clipboard_read_files__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_clipboard_read_files: (request) => {
    if (FujuDomWeb.keyDispatching && FujuDomWeb.pasteKey && !FujuDomWeb.isNativeFieldTarget(document.activeElement)) {
      (FujuDomWeb.pendingReads ||= []).push([request, FujuDomWeb.PASTED_FILES]);
      FujuDomWeb.keyKeepsDefault = true;
    } else {
      FujuDomWeb.readPastedFiles(request);
    }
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

  fuju_domweb_locale__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_locale: () => {
    const text = FujuDomWeb.locale();
    return FujuDomWebHeap.writeStrings([text]) ? text.length : 0;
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
    window.removeEventListener('languagechange', FujuDomWeb.onAppearance);
    if (observe) window.addEventListener('languagechange', FujuDomWeb.onAppearance);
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
    // Browsers move the baseline of level text to a whole pixel. Text that slopes keeps the fraction asked for: one pixel in
    // 2000 is enough for that (Chromium takes one in 4000 for level) and too little to see.
    ctx.setTransform(1, 5e-4, 0, 1, 0, 0);
    ctx.fillText(FujuDomWebHeap.text(text, length), x, y);
    ctx.setTransform(1, 0, 0, 1, 0, 0);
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

  fuju_domweb_enable_drop__deps: ['$FujuDomWeb'],
  fuju_domweb_enable_drop: (id) => FujuDomWeb.enableDrop(id),

  fuju_domweb_drop_read__deps: ['$FujuDomWeb'],
  fuju_domweb_drop_read: (request, batch) => FujuDomWeb.readDrop(request, batch),

  fuju_domweb_file_cancel__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_cancel: (request) => {
    FujuDomWeb.fileRequests.delete(request);
  },

  fuju_domweb_file_release__deps: ['$FujuDomWeb', '$FujuDomWebHeap'],
  fuju_domweb_file_release: (id) => {
    const value = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    // An open writer, known by its chain: a File has a stream too, its method.
    if (value && value.chain) value.chain.then(() => value.stream.close()).catch(() => value.stream.abort().catch(() => {}));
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
