// The browser side of Tryanks.Fuju.Web: an Emscripten JavaScript library linked into dotnet.native.js.

addToLibrary({
  $FujuDomWeb: {
    callbacks: null,
    scratch: 0,
    scratchChars: 0,
    busy: 0,
    queue: [],
    flushScheduled: false,
    windows: new Map(),
    popups: new Map(),
    fields: new Map(),
    fieldStyleEl: null,
    fieldStyleRules: new Map(),
    applyingFrame: false,
    channel: null,
    pendingRead: -1,
    pendingCopy: null,
    pendingCopyHtml: null,
    keyDispatching: false,
    keyKeepsDefault: false,
    host: null,
    firstFrameReported: false,
    uriFrame: null,
    safeAreaProbe: null,
    nextGradId: 1,
    nextClipId: 0,
    frameLog: null,

    // Must match Browser.Callbacks in Interop/Browser.cs.
    FRAME: 0,
    RESIZE: 1,
    POINTER: 2,
    WHEEL: 3,
    KEY: 4,
    TEXT: 5,
    FOCUS: 6,
    CLIPBOARD: 7,
    POSTED: 8,
    SCRATCH: 9,
    APPEARANCE: 10,
    FETCH: 11,
    IMAGE: 12,
    CLOSE_REQUESTED: 13,
    SAFE_AREA: 14,
    ACCESSIBILITY: 15,
    STATE: 16,
    FILE: 17,
    FONT: 18,
    TEXT_FIELD: 19,

    // Must match FrameOp in Presentation/FrameOp.cs.
    OP_RESET: 1,
    OP_FRAME_CLEAR: 2,
    OP_BEGIN_NODE: 3,
    OP_END_NODE: 4,
    OP_RETAIN_NODE: 5,
    OP_DROP_NODE: 6,
    OP_FILL_QUAD: 7,
    OP_DRAW_SHADOW: 8,
    OP_DRAW_UNDERLINE: 9,
    OP_PUSH_CLIP: 10,
    OP_POP_CLIP: 11,
    OP_PUSH_LAYER: 12,
    OP_POP_LAYER: 13,
    OP_PUSH_TRANSFORM: 14,
    OP_POP_TRANSFORM: 15,
    OP_DRAW_GLYPH_SPAN: 16,
    OP_DRAW_GLYPH_IMAGE: 17,
    OP_DEFINE_GLYPH_IMAGE: 18,
    OP_DRAW_PATH: 19,
    OP_DRAW_IMAGE: 20,
    OP_RELEASE_BITMAP: 21,
    OP_PLACE_TEXT_FIELD: 22,
    OP_RELEASE_GLYPH_IMAGE: 23,
    OP_KEEP_NODE: 24,
    OP_PUSH_CLIP_PATH: 25,

    call(slot, ...args) {
      return FujuDomWeb.callbacks[slot](...args);
    },

    deliver(fn) {
      if (FujuDomWeb.busy > 0) {
        FujuDomWeb.queue.push(fn);
        FujuDomWeb.scheduleFlush();
        return undefined;
      }
      FujuDomWeb.busy++;
      try {
        return fn();
      } finally {
        FujuDomWeb.busy--;
        if (FujuDomWeb.busy === 0 && FujuDomWeb.queue.length > 0) FujuDomWeb.scheduleFlush();
      }
    },

    scheduleFlush() {
      if (FujuDomWeb.flushScheduled) return;
      FujuDomWeb.flushScheduled = true;
      queueMicrotask(() => {
        FujuDomWeb.flushScheduled = false;
        while (FujuDomWeb.queue.length > 0 && FujuDomWeb.busy === 0) FujuDomWeb.deliver(FujuDomWeb.queue.shift());
      });
    },

    guard(fn) {
      FujuDomWeb.busy++;
      try {
        return fn();
      } finally {
        FujuDomWeb.busy--;
        if (FujuDomWeb.busy === 0 && FujuDomWeb.queue.length > 0) FujuDomWeb.scheduleFlush();
      }
    },

    writeStrings(...strings) {
      let total = 0;
      for (const s of strings) total += s.length;
      if (total > FujuDomWeb.scratchChars) {
        const pointer = FujuDomWeb.call(FujuDomWeb.SCRATCH, total);
        if (!pointer) return false;
        FujuDomWeb.scratch = pointer;
        FujuDomWeb.scratchChars = Math.max(total, FujuDomWeb.scratchChars * 2);
      }
      let index = FujuDomWeb.scratch >> 1;
      for (const s of strings) {
        for (let i = 0; i < s.length; i++) HEAPU16[index++] = s.charCodeAt(i);
      }
      return true;
    },

    writeBytes(bytes) {
      const neededChars = (bytes.length + 1) >> 1;
      if (neededChars > FujuDomWeb.scratchChars) {
        const pointer = FujuDomWeb.call(FujuDomWeb.SCRATCH, neededChars);
        if (!pointer) return false;
        FujuDomWeb.scratch = pointer;
        FujuDomWeb.scratchChars = Math.max(neededChars, FujuDomWeb.scratchChars * 2);
      }
      if (bytes.length > 0) HEAPU8.set(bytes, FujuDomWeb.scratch);
      return true;
    },

    sniffImageMime(bytes) {
      if (bytes.length >= 3 && bytes[0] === 0xff && bytes[1] === 0xd8 && bytes[2] === 0xff) return 'image/jpeg';
      if (bytes.length >= 8 && bytes[0] === 0x89 && bytes[1] === 0x50 && bytes[2] === 0x4e && bytes[3] === 0x47) return 'image/png';
      if (bytes.length >= 6 && bytes[0] === 0x47 && bytes[1] === 0x49 && bytes[2] === 0x46 && bytes[3] === 0x38) return 'image/gif';
      if (bytes.length >= 12 && bytes[0] === 0x52 && bytes[1] === 0x49 && bytes[2] === 0x46 && bytes[3] === 0x46
          && bytes[8] === 0x57 && bytes[9] === 0x45 && bytes[10] === 0x42 && bytes[11] === 0x50) return 'image/webp';
      if (bytes.length >= 12 && bytes[4] === 0x66 && bytes[5] === 0x74 && bytes[6] === 0x79 && bytes[7] === 0x70) {
        const brand = String.fromCharCode(bytes[8], bytes[9], bytes[10], bytes[11]);
        if (brand === 'avif' || brand === 'avis') return 'image/avif';
      }
      if (bytes.length >= 2 && bytes[0] === 0x42 && bytes[1] === 0x4d) return 'image/bmp';
      if (bytes.length >= 4 && bytes[0] === 0x00 && bytes[1] === 0x00 && (bytes[2] === 0x01 || bytes[2] === 0x02) && bytes[3] === 0x00) return 'image/x-icon';
      return '';
    },

    imageCoverSize(w, h, desiredW, desiredH) {
      if (w <= 0 || h <= 0) return [1, 1];
      if (desiredW <= 0 && desiredH <= 0) return [w, h];
      const sw = desiredW > 0 ? desiredW / w : 0;
      const sh = desiredH > 0 ? desiredH / h : 0;
      const scale = Math.max(sw, sh);
      if (scale <= 0 || scale >= 0.999) return [w, h];
      return [
        Math.max(1, Math.min(w, Math.ceil(w * scale - 1e-6))),
        Math.max(1, Math.min(h, Math.ceil(h * scale - 1e-6))),
      ];
    },

    imageError(request, message) {
      const text = message ? String(message) : 'Image decode failed.';
      FujuDomWeb.deliver(() => {
        if (FujuDomWeb.writeStrings(text)) FujuDomWeb.call(FujuDomWeb.IMAGE, request, 0, text.length, 0, 0, 0, 0, 0);
        else FujuDomWeb.call(FujuDomWeb.IMAGE, request, 0, 0, 0, 0, 0, 0, 0);
      });
    },

    imageCanvasPixels(source, width, height) {
      const canvas = document.createElement('canvas');
      canvas.width = width;
      canvas.height = height;
      const ctx = canvas.getContext('2d', { willReadFrequently: true });
      if (!ctx) throw new Error('Canvas 2D context is unavailable.');
      ctx.drawImage(source, 0, 0, width, height);
      const data = ctx.getImageData(0, 0, width, height).data;
      return new Uint8Array(data.buffer, data.byteOffset, data.byteLength);
    },

    async decodeImage(request, bytes, wantPixels, desiredW, desiredH) {
      const mime = FujuDomWeb.sniffImageMime(bytes);
      const canUseImageDecoder = typeof ImageDecoder === 'function'
        && (mime === 'image/gif' || mime === 'image/webp' || mime === 'image/avif')
        && await ImageDecoder.isTypeSupported(mime).catch(() => false);

      if (canUseImageDecoder) {
        let decoder = null;
        try {
          decoder = new ImageDecoder({ data: bytes, type: mime, preferAnimation: true });
          await decoder.tracks.ready;
          const track = decoder.tracks.selectedTrack;
          if (!track) throw new Error('The image has no decodable track.');
          const frameCount = Math.max(1, track.frameCount | 0);
          const animated = track.animated || frameCount > 1;
          const first = await decoder.decode({ frameIndex: 0, completeFramesOnly: true });
          let intrinsicW = 0;
          let intrinsicH = 0;
          try {
            intrinsicW = first.image.displayWidth || first.image.codedWidth || 0;
            intrinsicH = first.image.displayHeight || first.image.codedHeight || 0;
            if (intrinsicW <= 0 || intrinsicH <= 0) throw new Error('The image has no size.');
            if (!wantPixels) {
              FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 1, intrinsicW, intrinsicH, animated ? 1 : 0, 0, 0, 0));
              return;
            }
            const [targetW, targetH] = FujuDomWeb.imageCoverSize(intrinsicW, intrinsicH, desiredW, desiredH);
            const rawLoops = track.repetitionCount;
            const loopCount = !animated ? 1 : (!Number.isFinite(rawLoops) ? 0 : Math.max(1, Math.round(rawLoops) + 1));
            FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 2, targetW, targetH, intrinsicW, intrinsicH, frameCount, loopCount));

            for (let i = 0; i < frameCount; i++) {
              const res = i === 0 ? first : await decoder.decode({ frameIndex: i, completeFramesOnly: true });
              try {
                const pixels = FujuDomWeb.imageCanvasPixels(res.image, targetW, targetH);
                const durationMs = animated ? Math.max(0, Math.round((res.image.duration || 0) / 1000)) : 0;
                FujuDomWeb.deliver(() => {
                  if (!FujuDomWeb.writeBytes(pixels)) {
                    FujuDomWeb.call(FujuDomWeb.IMAGE, request, 0, 0, 0, 0, 0, 0, 0);
                    return;
                  }
                  FujuDomWeb.call(FujuDomWeb.IMAGE, request, 3, i, durationMs, pixels.length, 0, 0, 0);
                });
              } finally {
                if (i !== 0 && res.image) res.image.close();
              }
            }
            FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 4, 0, 0, 0, 0, 0, 0));
          } finally {
            if (first.image) first.image.close();
          }
          return;
        } finally {
          if (decoder) decoder.close();
        }
      }

      const blob = mime ? new Blob([bytes], { type: mime }) : new Blob([bytes]);
      const bitmap = await createImageBitmap(blob, { imageOrientation: 'from-image', premultiplyAlpha: 'none' });
      try {
        const intrinsicW = bitmap.width | 0;
        const intrinsicH = bitmap.height | 0;
        if (intrinsicW <= 0 || intrinsicH <= 0) throw new Error('The image has no size.');
        if (!wantPixels) {
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 1, intrinsicW, intrinsicH, 0, 0, 0, 0));
          return;
        }
        const [targetW, targetH] = FujuDomWeb.imageCoverSize(intrinsicW, intrinsicH, desiredW, desiredH);
        const pixels = FujuDomWeb.imageCanvasPixels(bitmap, targetW, targetH);
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 2, targetW, targetH, intrinsicW, intrinsicH, 1, 1));
        FujuDomWeb.deliver(() => {
          if (!FujuDomWeb.writeBytes(pixels)) {
            FujuDomWeb.call(FujuDomWeb.IMAGE, request, 0, 0, 0, 0, 0, 0, 0);
            return;
          }
          FujuDomWeb.call(FujuDomWeb.IMAGE, request, 3, 0, 0, pixels.length, 0, 0, 0);
        });
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.IMAGE, request, 4, 0, 0, 0, 0, 0, 0));
      } finally {
        bitmap.close();
      }
    },

    textCanvas: null,
    textFont: null,
    textContext(family, language, weight, italic, rtl, size) {
      if (!FujuDomWeb.textCanvas) {
        const canvas = document.createElement('canvas');
        canvas.width = canvas.height = 64;
        canvas.setAttribute('aria-hidden', 'true');
        canvas.style.cssText = 'position:fixed;left:0;top:0;width:1px;height:1px;visibility:hidden;pointer-events:none;';
        document.body.appendChild(canvas);
        FujuDomWeb.textCanvas = canvas.getContext('2d', { willReadFrequently: true });
      }
      const ctx = FujuDomWeb.textCanvas;
      const lang = language || navigator.language || '';
      const font = (italic ? 'italic ' : '') + weight + ' ' + size + 'px ' + (family ? JSON.stringify(family) + ', ' : '') + 'sans-serif';
      const key = font + '|' + lang + '|' + rtl;
      if (FujuDomWeb.textFont !== key) {
        FujuDomWeb.textFont = key;
        if (ctx.canvas.lang !== lang) ctx.canvas.lang = lang;
        if ('lang' in ctx) ctx.lang = lang;
        ctx.font = font;
        // Text spans set font-kerning: normal; the canvas's default (auto) leaves kerning to the browser, and Firefox
        // then measures Japanese in its fallback font without the kerning it draws the span with.
        ctx.fontKerning = 'normal';
        // And they advance by unhinted widths, which the canvas measures with where it can.
        if ('textRendering' in ctx) ctx.textRendering = 'geometricPrecision';
        ctx.direction = rtl ? 'rtl' : 'ltr';
        ctx.textAlign = 'left';
        ctx.textBaseline = 'alphabetic';
        ctx.fillStyle = '#000';
      }
      return ctx;
    },

    text(pointer, length) {
      return FujuDomWeb.utf16(pointer, length);
    },

    hostElement() {
      if (FujuDomWeb.host) return FujuDomWeb.host;
      FujuDomWeb.host = document.getElementById('fuju') || document.querySelector('[data-fuju]') || document.body;
      return FujuDomWeb.host;
    },

    isFullScreen() {
      return (document.fullscreenElement || document.webkitFullscreenElement || null) === FujuDomWeb.hostElement();
    },

    layer() {
      return FujuDomWeb.isFullScreen() ? FujuDomWeb.hostElement() : document.body;
    },

    reportState(w) {
      if (!w || w.closed) return;
      const state = w.main && FujuDomWeb.isFullScreen() ? 3 : 0;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.STATE, w.id, state));
    },

    onFullScreenChange() {
      const layer = FujuDomWeb.layer();
      for (const w of FujuDomWeb.windows.values()) {
        if (!w.main && w.element.parentNode !== layer) layer.appendChild(w.element);
      }
      for (const w of FujuDomWeb.windows.values()) {
        if (w.main) FujuDomWeb.reportState(w);
      }
    },

    modifiers(e) {
      let m = 0;
      if (e.shiftKey) m |= 1;
      if (e.ctrlKey) m |= 2;
      if (e.altKey) m |= 4;
      if (e.metaKey) m |= 8;
      if (e.getModifierState) {
        if (e.getModifierState('CapsLock')) m |= 256;
        if (e.getModifierState('NumLock')) m |= 512;
      }
      return m;
    },

    isApple() {
      const platform = (navigator.userAgentData && navigator.userAgentData.platform) || navigator.platform || '';
      return /mac|iphone|ipad|ipod/i.test(platform);
    },

    isNativeFieldTarget(el) {
      return !!(el && el.hasAttribute && el.hasAttribute('data-fuju-field'));
    },

    windowOwnsFocus(w) {
      const active = document.activeElement;
      if (!active) return false;
      if (active === w.input || active === w.password) return true;
      if (w.a11yRoot && w.a11yRoot.contains(active)) return true;
      if (FujuDomWeb.isNativeFieldTarget(active)) {
        if (active.__fujuRootWindowId === w.id) return true;
        return !!(w.element && w.element.contains(active));
      }
      return false;
    },

    CURSORS: ['default', 'pointer', 'text', 'vertical-text', 'crosshair', 'grab', 'grabbing', 'not-allowed', 'copy',
      'alias', 'context-menu', 'help', 'wait', 'progress', 'move', 'ew-resize', 'ns-resize', 'nwse-resize', 'nesw-resize',
      'col-resize', 'row-resize', 'zoom-in', 'zoom-out', 'none'],

    INPUT_MODES: ['text', 'text', 'text', 'decimal', 'tel', 'email', 'url', 'search'],

    createSurface(w) {
      const surface = document.createElement('div');
      surface.className = 'fuju-surface';
      // Important: never set aria-hidden on the surface root itself so focusable native fields inside it remain valid.
      surface.style.cssText = 'position:absolute;inset:0;overflow:hidden;overflow:clip;' +
        'touch-action:none;user-select:none;-webkit-user-select:none;outline:none;cursor:' + FujuDomWeb.CURSORS[w.cursor];
      w.element.insertBefore(surface, w.element.firstChild);
      w.surface = surface;
      w.nodes = new Map();
      w.nodes.set(0, surface);
      w.bitmaps = new Map();
      FujuDomWeb.attachSurface(w);
      return surface;
    },

    measure(w, entry) {
      const rect = w.surface.getBoundingClientRect();
      let cssWidth = rect.width, cssHeight = rect.height;
      if (entry && entry.contentBoxSize && entry.contentBoxSize[0]) {
        cssWidth = entry.contentBoxSize[0].inlineSize;
        cssHeight = entry.contentBoxSize[0].blockSize;
      }
      const dpr = window.devicePixelRatio || 1;
      const pxWidth = Math.max(0, Math.round(cssWidth * dpr));
      const pxHeight = Math.max(0, Math.round(cssHeight * dpr));
      return { cssWidth, cssHeight, pxWidth, pxHeight, dpr };
    },

    onResize(w, entry) {
      if (w.closed) return;
      const m = FujuDomWeb.measure(w, entry);
      const old = w.metrics;
      if (old && old.cssWidth === m.cssWidth && old.cssHeight === m.cssHeight && old.pxWidth === m.pxWidth &&
          old.pxHeight === m.pxHeight && old.dpr === m.dpr) return;
      w.metrics = m;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.RESIZE, w.id, m.cssWidth, m.cssHeight, m.pxWidth, m.pxHeight, m.dpr));
      if (w.frameRequested && !w.closed) {
        cancelAnimationFrame(w.frameHandle);
        FujuDomWeb.runFrame(w, performance.now());
      }
    },

    watchScale(w) {
      if (w.scaleQuery) w.scaleQuery.removeEventListener('change', w.onScale);
      w.scaleQuery = matchMedia('(resolution: ' + (window.devicePixelRatio || 1) + 'dppx)');
      w.onScale = () => { FujuDomWeb.onResize(w, null); FujuDomWeb.watchScale(w); };
      w.scaleQuery.addEventListener('change', w.onScale);
    },

    runFrame(w, time) {
      w.frameRequested = false;
      w.frameHandle = 0;
      if (w.closed) return;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FRAME, w.id, time));
      if (!FujuDomWeb.firstFrameReported) {
        FujuDomWeb.firstFrameReported = true;
        const host = FujuDomWeb.hostElement();
        host.removeAttribute('data-fuju-loading');
        host.dispatchEvent(new CustomEvent('fuju:first-frame', { bubbles: true, detail: { time: performance.now() } }));
      }
    },

    position(w, e) {
      const rect = w.surface.getBoundingClientRect();
      return [e.clientX - rect.left, e.clientY - rect.top];
    },

    pointer(w, e, kind, button, clicks) {
      const [x, y] = FujuDomWeb.position(w, e);
      const type = e.pointerType === 'touch' ? 1 : e.pointerType === 'pen' ? 2 : 0;
      const id = type === 0 ? 0 : e.pointerId >>> 0;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.POINTER, w.id, kind, id, type, button, clicks, x, y, FujuDomWeb.modifiers(e)));
    },

    touchAt: -10000,
    followsTouch() {
      return performance.now() - FujuDomWeb.touchAt < 1000;
    },

    MOVE: 0, DOWN: 1, UP: 2, LEAVE: 3, CANCEL: 4,
    button(b) { return b === 0 ? 1 : b === 2 ? 2 : b === 1 ? 3 : -1; },

    attachSurface(w) {
      const surface = w.surface;
      const on = (type, fn, options) => surface.addEventListener(type, fn, options);

      on('mousedown', (e) => {
        const nativeField = FujuDomWeb.isNativeFieldTarget(e.target);
        if (!nativeField) e.preventDefault();
        if (FujuDomWeb.followsTouch()) return;
        const b = FujuDomWeb.button(e.button);
        if (b > 0) FujuDomWeb.pointer(w, e, FujuDomWeb.DOWN, b, e.detail);
        if (!w.isPopup && !nativeField && !FujuDomWeb.isNativeFieldTarget(document.activeElement)) FujuDomWeb.focusInput(w);
      });
      on('mouseup', (e) => {
        if (FujuDomWeb.followsTouch()) return;
        const b = FujuDomWeb.button(e.button);
        if (b > 0) FujuDomWeb.pointer(w, e, FujuDomWeb.UP, b, e.detail);
        if (!w.isPopup && w.textInput && w.textInput.active && !FujuDomWeb.isNativeFieldTarget(document.activeElement)) {
          FujuDomWeb.focusInput(w);
        }
      });
      on('pointerdown', (e) => {
        const nativeField = FujuDomWeb.isNativeFieldTarget(e.target);
        if (!nativeField) {
          try { surface.setPointerCapture(e.pointerId); } catch (_) { }
        }
        if (e.pointerType === 'mouse') return;
        if (!nativeField) e.preventDefault();
        FujuDomWeb.touchAt = performance.now();
        const b = FujuDomWeb.button(e.button);
        if (b > 0) FujuDomWeb.pointer(w, e, FujuDomWeb.DOWN, b, 0);
        if (!w.isPopup && !nativeField && !FujuDomWeb.isNativeFieldTarget(document.activeElement)) FujuDomWeb.focusInput(w);
      });
      on('pointerup', (e) => {
        if (e.pointerType === 'mouse') return;
        FujuDomWeb.touchAt = performance.now();
        const b = FujuDomWeb.button(e.button);
        if (b > 0) FujuDomWeb.pointer(w, e, FujuDomWeb.UP, b, 0);
        if (w.isPopup || !w.textInput || !w.textInput.active || FujuDomWeb.isNativeFieldTarget(document.activeElement)) return;
        const focused = document.activeElement;
        if ((focused === w.input || focused === w.password) && w.focusedReadOnly) focused.blur();
        FujuDomWeb.focusInput(w);
      });
      on('pointermove', (e) => {
        if (e.button >= 0 && e.pointerType !== 'mouse') {
          const b = FujuDomWeb.button(e.button);
          if (b > 0) FujuDomWeb.pointer(w, e, (e.buttons & (1 << e.button)) ? FujuDomWeb.DOWN : FujuDomWeb.UP, b, 0);
          return;
        }
        FujuDomWeb.pointer(w, e, FujuDomWeb.MOVE, 0, 0);
      });
      on('pointercancel', (e) => FujuDomWeb.pointer(w, e, FujuDomWeb.CANCEL, 0, 0));
      on('pointerleave', (e) => FujuDomWeb.pointer(w, e, FujuDomWeb.LEAVE, 0, 0));
      on('contextmenu', (e) => {
        if (!FujuDomWeb.isNativeFieldTarget(e.target)) e.preventDefault();
      });
      on('wheel', (e) => {
        // A multiline field that can still scroll that way scrolls itself; the rest goes to Fuju.
        if (FujuDomWeb.fieldScrolls(e.target, e.deltaX, e.deltaY)) return;
        e.preventDefault();
        const [x, y] = FujuDomWeb.position(w, e);
        const legacy = e.wheelDeltaY !== undefined ? e.wheelDeltaY : 0;
        const legacyX = e.wheelDeltaX !== undefined ? e.wheelDeltaX : 0;
        const notched = e.deltaMode !== 0 || ((legacy !== 0 || legacyX !== 0) && legacy % 120 === 0 && legacyX % 120 === 0) ? 1 : 0;
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.WHEEL, w.id, x, y, e.deltaX, e.deltaY, e.deltaMode, notched, FujuDomWeb.modifiers(e)));
      }, { passive: false });

      w.observer = new ResizeObserver((entries) => {
        for (const entry of entries) FujuDomWeb.onResize(w, entry);
      });
      try {
        w.observer.observe(surface, { box: 'device-pixel-content-box' });
      } catch (_) {
        w.observer.observe(surface);
      }
    },

    // The hidden inputs are hidden from assistive technology except while one has the focus, when hiding it would hide
    // the focus (browsers warn of that): only while Fuju's focused element takes text without a native field, or while
    // the window has no accessibility mirror. Then it is named after what has the focus in the mirror, or after the
    // window, so that it is never an unnamed text box.
    exposeHiddenInput(w, input) {
      const focused = w.a11yFocused && w.a11yFocused.isConnected ? w.a11yFocused : null;
      const name = (focused && (focused.getAttribute('aria-label') || focused.textContent || '').trim()) ||
        w.element.getAttribute('aria-label') || document.title || 'Application';
      if (input.getAttribute('aria-label') !== name) input.setAttribute('aria-label', name);
      input.removeAttribute('aria-hidden');
    },

    fieldScrolls(target, dx, dy) {
      if (!FujuDomWeb.isNativeFieldTarget(target) || target.tagName !== 'TEXTAREA') return false;
      const canY = dy < 0 ? target.scrollTop > 0 : dy > 0 && target.scrollTop + target.clientHeight < target.scrollHeight - 1;
      const canX = dx < 0 ? target.scrollLeft > 0 : dx > 0 && target.scrollLeft + target.clientWidth < target.scrollWidth - 1;
      return canY || canX;
    },

    focusHiddenInput(w, input) {
      FujuDomWeb.exposeHiddenInput(w, input);
      if (document.activeElement !== input) input.focus({ preventScroll: true });
    },

    // The element that has the page's focus while the window has it, where keys arrive and what assistive technology
    // sees as focused: while text input is active without a native field, the hidden input of its kind; otherwise the
    // mirror of Fuju's focused element, or the window's, or (without a mirror) the hidden input. A native field that has
    // Fuju's focus takes the page's itself (fuju_domweb_textfield_set_focused); it is never the target here, so that
    // a field Fuju takes the focus from (`leaving`) hands it to the window.
    focusTarget(w, leaving) {
      if (w.textInput.active) return w.textInput.purpose === 2 ? w.password : w.input;
      const focused = w.a11yFocused && w.a11yFocused.isConnected ? w.a11yFocused : null;
      if (focused) return focused;
      if (w.a11yFocusedField && w.a11yFocusedField !== leaving && !w.a11yFocusedField.disposed) return null;
      return (w.a11yWindow && w.a11yWindow.isConnected ? w.a11yWindow : null) || w.input;
    },

    // The window's own element: its place in the mirror, or the hidden input before there is one.
    focusWindowElement(w) {
      const target = w.a11yWindow && w.a11yWindow.isConnected ? w.a11yWindow : null;
      if (!target) {
        FujuDomWeb.focusHiddenInput(w, w.input);
        return;
      }
      FujuDomWeb.a11yFocusing = true;
      try {
        target.focus({ preventScroll: true });
      } finally {
        FujuDomWeb.a11yFocusing = false;
      }
    },

    focusInput(w, leaving) {
      const target = FujuDomWeb.focusTarget(w, leaving);
      if (!target) return;
      if (target === w.input || target === w.password) {
        FujuDomWeb.focusHiddenInput(w, target);
        return;
      }
      if (document.activeElement === target) return;
      FujuDomWeb.a11yFocusing = true;
      try {
        target.focus({ preventScroll: true });
      } finally {
        FujuDomWeb.a11yFocusing = false;
      }
    },

    createInput(w, tag) {
      const input = document.createElement(tag);
      if (tag === 'input') input.type = 'password';
      input.setAttribute('autocomplete', 'off');
      input.setAttribute('autocorrect', 'off');
      input.setAttribute('autocapitalize', 'off');
      input.setAttribute('spellcheck', 'false');
      input.setAttribute('aria-hidden', 'true');
      input.tabIndex = -1;
      input.readOnly = true;
      input.setAttribute('inputmode', 'none');
      input.style.cssText = 'position:absolute;left:0;top:0;width:1px;height:1px;padding:0;margin:0;border:0;' +
        'outline:none;resize:none;overflow:hidden;opacity:0;color:transparent;background:transparent;' +
        'caret-color:transparent;font-size:16px;line-height:1;white-space:pre;z-index:-1;';
      w.element.appendChild(input);
      FujuDomWeb.attachInput(w, input);
      return input;
    },

    sendText(w, kind, text, start, length) {
      FujuDomWeb.deliver(() => {
        if (FujuDomWeb.writeStrings(text)) FujuDomWeb.call(FujuDomWeb.TEXT, w.id, kind, text.length, start, length);
      });
    },

    reportComposition(w, input) {
      if (!w.composing) return;
      const text = input.value;
      const start = input.selectionStart || 0;
      const length = Math.max(0, (input.selectionEnd || 0) - start);
      if (text === w.lastComposition && start === w.lastSelection && length === w.lastSelectionLength) return;
      w.lastComposition = text;
      w.lastSelection = start;
      w.lastSelectionLength = length;
      FujuDomWeb.sendText(w, 2, text, start, length);
    },

    attachInput(w, input) {
      const on = (type, fn) => input.addEventListener(type, fn);
      on('keydown', (e) => {
        if (e.isComposing || e.keyCode === 229) return;
        if (e.code === 'Backspace' || e.code === 'Delete') w.lastDeleteKeyAt = performance.now();
        FujuDomWeb.key(w, e, 0);
      });
      on('keyup', (e) => {
        if (e.isComposing) return;
        FujuDomWeb.key(w, e, 1);
      });
      on('beforeinput', (e) => {
        if (!w.textInput.active) { e.preventDefault(); return; }
        const type = e.inputType || '';
        if (!e.isComposing && !w.composing && (type === 'deleteContentBackward' || type === 'deleteContentForward')) {
          if (performance.now() - (w.lastDeleteKeyAt || 0) > 50) {
            e.preventDefault();
            const k = type === 'deleteContentForward' ? 'Delete' : 'Backspace';
            const synth = { code: k, key: k, shiftKey: false, ctrlKey: false, altKey: false, metaKey: false, repeat: false };
            FujuDomWeb.key(w, synth, 0);
            FujuDomWeb.key(w, synth, 1);
          }
        }
      });
      on('input', (e) => {
        if (!w.textInput.active) { input.value = ''; return; }
        if (e.isComposing || w.composing) { FujuDomWeb.reportComposition(w, input); return; }
        const type = e.inputType || '';
        if (type === 'insertCompositionText' || type === 'insertFromComposition' || w.compositionJustEnded) return;
        if (type === 'insertText' || type === 'insertReplacementText') {
          const data = e.data !== null && e.data !== undefined ? e.data : input.value;
          if (data) FujuDomWeb.sendText(w, 0, data, 0, 0);
        } else if ((type === 'insertLineBreak' || type === 'insertParagraph') && w.textInput.purpose === 1) {
          FujuDomWeb.sendText(w, 0, '\n', 0, 0);
        }
        input.value = '';
      });
      on('compositionstart', () => {
        if (!w.textInput.active || w.discardComposition) return;
        w.composing = true;
        w.lastComposition = null;
        input.value = '';
        FujuDomWeb.sendText(w, 1, '', 0, 0);
      });
      on('compositionupdate', () => setTimeout(() => FujuDomWeb.reportComposition(w, input), 0));
      on('compositionend', (e) => {
        if (!w.composing) return;
        w.composing = false;
        if (w.discardComposition) return;
        const data = e.data || '';
        if (data) FujuDomWeb.sendText(w, 0, data, 0, 0);
        FujuDomWeb.sendText(w, 3, '', 0, 0);
        w.compositionJustEnded = true;
        setTimeout(() => { w.compositionJustEnded = false; if (!w.composing) input.value = ''; }, 0);
      });
      on('focus', () => {
        FujuDomWeb.exposeHiddenInput(w, input);
        w.focusedReadOnly = input.readOnly;
        FujuDomWeb.setFocus(w, document.hasFocus());
      });
      on('blur', () => queueMicrotask(() => {
        if (document.activeElement !== input) {
          input.setAttribute('aria-hidden', 'true');
          input.removeAttribute('aria-label');
        }
        if (!FujuDomWeb.windowOwnsFocus(w)) FujuDomWeb.setFocus(w, false);
      }));
      on('paste', (e) => {
        const text = e.clipboardData ? e.clipboardData.getData('text/plain') : '';
        e.preventDefault();
        if (FujuDomWeb.pendingRead >= 0) {
          const request = FujuDomWeb.pendingRead;
          FujuDomWeb.pendingRead = -1;
          FujuDomWeb.clipboardResult(request, 1, text);
        } else if (w.textInput.active && text) {
          FujuDomWeb.sendText(w, 0, text, 0, 0);
        }
      });
    },

    setFocus(w, focused) {
      if (w.closed || w.focused === focused) return;
      w.focused = focused;
      // A window that loses the focus with the page is given it back when the page has it again (the window's focus
      // event), even when the browser has no element to give it to.
      w.deactivated = !focused && !document.hasFocus();
      // Counts the focus changes reported to Fuju; the verification scripts read it.
      w.element.__fujuFocusReports = (w.element.__fujuFocusReports || 0) + 1;
      if (!focused && w.composing) w.composing = false;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FOCUS, w.id, focused ? 1 : 0));
    },

    key(w, e, up) {
      FujuDomWeb.keyDispatching = true;
      FujuDomWeb.keyKeepsDefault = false;
      let handled = 0;
      try {
        handled = FujuDomWeb.deliver(() => FujuDomWeb.writeStrings(e.code || '', e.key || '')
          ? FujuDomWeb.call(FujuDomWeb.KEY, w.id, up, (e.code || '').length, (e.key || '').length, FujuDomWeb.modifiers(e), e.repeat ? 1 : 0)
          : 0) || 0;
      } finally {
        FujuDomWeb.keyDispatching = false;
      }
      if (handled && !FujuDomWeb.keyKeepsDefault && typeof e.preventDefault === 'function') e.preventDefault();
      if (FujuDomWeb.pendingRead >= 0 && FujuDomWeb.keyKeepsDefault) {
        const request = FujuDomWeb.pendingRead;
        setTimeout(() => {
          if (FujuDomWeb.pendingRead === request) {
            FujuDomWeb.pendingRead = -1;
            FujuDomWeb.clipboardResult(request, 0, '');
          }
        }, 0);
      }
      return !!handled;
    },

    clipboardResult(request, status, text) {
      FujuDomWeb.deliver(() => {
        const ok = status === 1 && FujuDomWeb.writeStrings(text);
        FujuDomWeb.call(FujuDomWeb.CLIPBOARD, request, ok ? 1 : status === 1 ? 0 : status, ok ? text.length : 0);
      });
    },

    copyCommand(value, html) {
      FujuDomWeb.pendingCopy = value;
      FujuDomWeb.pendingCopyHtml = html;
      let ok = false;
      try {
        ok = document.execCommand('copy');
      } catch (_) {
        ok = false;
      } finally {
        FujuDomWeb.pendingCopy = null;
        FujuDomWeb.pendingCopyHtml = null;
      }
      return ok ? 1 : -1;
    },

    measureInsets() {
      if (!FujuDomWeb.safeAreaProbe) {
        const p = document.createElement('div');
        p.setAttribute('aria-hidden', 'true');
        p.style.cssText = 'position:fixed;left:0;top:0;width:0;height:0;visibility:hidden;pointer-events:none;' +
          'padding:env(safe-area-inset-top,0px) env(safe-area-inset-right,0px) env(safe-area-inset-bottom,0px) env(safe-area-inset-left,0px);';
        FujuDomWeb.safeAreaProbe = p;
      }
      const probe = FujuDomWeb.safeAreaProbe;
      if (!probe.isConnected && document.body) document.body.appendChild(probe);
      let st = 0, sr = 0, sb = 0, sl = 0;
      if (probe.isConnected) {
        const cs = getComputedStyle(probe);
        st = parseFloat(cs.paddingTop) || 0;
        sr = parseFloat(cs.paddingRight) || 0;
        sb = parseFloat(cs.paddingBottom) || 0;
        sl = parseFloat(cs.paddingLeft) || 0;
      }
      let kb = 0;
      const vv = window.visualViewport;
      if (vv) kb = Math.max(0, Math.round(window.innerHeight - (vv.height + vv.offsetTop)));
      return { st, sr, sb, sl, kt: 0, kr: 0, kb, kl: 0 };
    },

    pushInsetsForWindow(w) {
      if (!w || w.closed || w.isPopup) return;
      const ins = FujuDomWeb.measureInsets();
      const prev = w.lastInsets;
      if (prev && prev.st === ins.st && prev.sr === ins.sr && prev.sb === ins.sb && prev.sl === ins.sl && prev.kb === ins.kb) return;
      w.lastInsets = ins;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.SAFE_AREA, w.id, ins.st, ins.sr, ins.sb, ins.sl, ins.kt, ins.kr, ins.kb, ins.kl));
    },

    pushAllInsets() {
      for (const w of FujuDomWeb.windows.values()) {
        if (!w.isPopup) FujuDomWeb.pushInsetsForWindow(w);
      }
    },

    handleGlobalPointerDown(e) {
      if (FujuDomWeb.popups.size === 0) return;
      const target = e.target;
      const list = Array.from(FujuDomWeb.popups.values());
      for (const p of list) {
        if (p.element && target && p.element.contains(target)) return;
      }
      for (let i = list.length - 1; i >= 0; i--) {
        const p = list[i];
        let rootId = p.ownerId;
        while (FujuDomWeb.popups.has(rootId)) rootId = FujuDomWeb.popups.get(rootId).ownerId;
        const owner = FujuDomWeb.windows.get(rootId);
        if (owner && owner.element && target && owner.element.contains(target)) continue;
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.CLOSE_REQUESTED, p.id));
      }
    },

    // ---- The accessibility mirror ----
    //
    // C# (WebAccessibility.cs) sends the whole tree on each change as JSON: per element its id (lo, hi), tag, input type,
    // attributes (role and ARIA, all decided in C#), text, value, checked, bounds relative to its parent's and what it
    // does. The mirror keeps one DOM element per id across updates and changes only what differs, so the focused
    // element, a screen reader's place in the page and live regions survive; the page's focus follows Fuju's. A native
    // text field has no mirror element: it is the element, and takes the attributes (fieldAttrs); in its place the mirror
    // keeps an empty element that owns it (aria-owns), so that it is read where it is in the tree.

    a11yFocusing: false,

    // The keys a mirror element would act on by itself (a button's click, a check box's toggle, a slider's step, the
    // page's scrolling) do nothing there even when Fuju leaves them: Fuju has had them.
    MIRROR_KEYS: ['Enter', ' ', 'Spacebar', 'ArrowUp', 'ArrowDown', 'ArrowLeft', 'ArrowRight', 'Home', 'End', 'PageUp', 'PageDown'],

    a11yKey(id, node) {
      return String(node.hi >>> 0) + ':' + String(node.lo >>> 0);
    },

    // The mirror's root takes the keys, the focus and the clipboard of every mirror element, as the hidden inputs do
    // theirs: a key is Fuju's, and a key Fuju leaves keeps no default action that would act on the mirror.
    createA11yRoot(w) {
      const root = document.createElement('div');
      root.className = 'fuju-a11y';
      root.style.cssText = 'position:absolute;inset:0;overflow:hidden;overflow:clip;pointer-events:none;opacity:0;z-index:-2;';
      const on = (type, fn) => root.addEventListener(type, fn);
      const keepDefault = (e) => {
        if (!e.defaultPrevented && FujuDomWeb.MIRROR_KEYS.includes(e.key)) e.preventDefault();
      };
      on('keydown', (e) => {
        if (e.isComposing || e.keyCode === 229) return;
        FujuDomWeb.key(w, e, 0);
        keepDefault(e);
      });
      on('keyup', (e) => {
        if (e.isComposing) return;
        FujuDomWeb.key(w, e, 1);
        keepDefault(e);
      });
      on('focusin', (e) => {
        const target = e.target;
        // A focus assistive technology moved to an element (not the one Fuju focused) is asked of Fuju.
        if (!FujuDomWeb.a11yFocusing && target.__fujuFocus && target !== w.a11yFocused) {
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.ACCESSIBILITY, w.id, target.__fujuLo, target.__fujuHi, 1, 0));
        }
        FujuDomWeb.setFocus(w, document.hasFocus());
      });
      on('focusout', () => queueMicrotask(() => {
        if (!w.closed && !FujuDomWeb.windowOwnsFocus(w)) FujuDomWeb.setFocus(w, false);
      }));
      on('paste', (e) => {
        const text = e.clipboardData ? e.clipboardData.getData('text/plain') : '';
        e.preventDefault();
        if (FujuDomWeb.pendingRead >= 0) {
          const request = FujuDomWeb.pendingRead;
          FujuDomWeb.pendingRead = -1;
          FujuDomWeb.clipboardResult(request, 1, text);
        }
      });
      w.element.appendChild(root);
      return root;
    },

    a11yCreate(w, node) {
      const tag = node.tag || 'div';
      const el = document.createElement(tag);
      if (tag === 'input') el.type = node.type || 'text';
      if (tag === 'button') el.type = 'button'; // never a form's submit button
      el.__fujuTag = tag;
      el.__fujuType = node.type || '';
      el.__fujuField = node.field === undefined ? -1 : node.field;
      el.__fujuLo = node.lo | 0;
      el.__fujuHi = node.hi | 0;
      el.__fujuAttrs = {};
      el.__fujuValue = '';
      el.setAttribute(node.field === undefined ? 'data-fuju-a11y-id' : 'data-fuju-a11y-slot', FujuDomWeb.a11yKey(w, node));
      el.style.cssText = 'position:absolute;box-sizing:border-box;margin:0;padding:0;border:0;pointer-events:auto;';
      const act = (kind, length) => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.ACCESSIBILITY, w.id, el.__fujuLo, el.__fujuHi, kind, length));
      el.addEventListener('click', (e) => {
        e.stopPropagation();
        // A native check box or radio button changes only when Fuju says so.
        if (tag === 'input' && (el.type === 'checkbox' || el.type === 'radio')) e.preventDefault();
        if (el.__fujuClick) act(0, 0);
      });
      if (tag === 'input' && el.type === 'range') {
        el.addEventListener('input', () => {
          const val = el.value || '';
          if (el.__fujuSetValue) {
            FujuDomWeb.deliver(() => {
              if (FujuDomWeb.writeStrings(val)) FujuDomWeb.call(FujuDomWeb.ACCESSIBILITY, w.id, el.__fujuLo, el.__fujuHi, 2, val.length);
            });
          }
          el.value = el.__fujuValue; // until Fuju's value comes back
        });
      }
      return el;
    },

    // Sets the attributes a list names and removes those the previous one named that this one does not.
    applyAttrs(el, old, attrs) {
      for (const name in old) {
        if (!(name in attrs)) el.removeAttribute(name);
      }
      for (const name in attrs) {
        if (old[name] !== attrs[name] || el.getAttribute(name) !== attrs[name]) el.setAttribute(name, attrs[name]);
      }
    },

    // A native field's attributes from the mirror (or none, when no element of the tree is the field), and whether it
    // is the focused element.
    applyFieldA11y(f, attrs, focused, key) {
      f.a11yAttrs = attrs;
      f.a11yKey = key;
      f.a11yFocused = !!focused;
      if (f.el) FujuDomWeb.applyFieldA11yToElement(f, f.el);
    },

    applyFieldA11yToElement(f, el) {
      const attrs = f.a11yAttrs || {};
      FujuDomWeb.applyAttrs(el, el.__fujuA11yAttrs || {}, attrs);
      el.__fujuA11yAttrs = attrs;
      FujuDomWeb.setAttr(el, 'data-fuju-a11y-id', f.a11yKey || null);
      FujuDomWeb.setAttr(el, 'data-fuju-focused', f.a11yFocused ? 'true' : null);
    },

    a11yUpdate(w, el, node, top) {
      FujuDomWeb.applyAttrs(el, el.__fujuAttrs, node.attrs || {});
      el.__fujuAttrs = node.attrs || {};

      if (node.text !== undefined && node.text !== null) {
        if (!el.__fujuText) {
          el.__fujuText = document.createTextNode('');
          el.insertBefore(el.__fujuText, el.firstChild);
        }
        if (el.__fujuText.data !== node.text) el.__fujuText.data = node.text;
      } else if (el.__fujuText) {
        el.__fujuText.remove();
        el.__fujuText = null;
      }

      if (node.value !== undefined) {
        el.__fujuValue = node.value;
        if (el.value !== node.value) el.value = node.value;
      }
      if (node.checked !== undefined) {
        el.checked = !!node.checked;
        el.indeterminate = !!node.indeterminate;
      }

      const b = node.bounds || [0, 0, 0, 0];
      const style = el.style;
      const left = b[0] + 'px', topPx = b[1] + 'px', width = Math.max(1, b[2]) + 'px', height = Math.max(1, b[3]) + 'px';
      if (style.left !== left) style.left = left;
      if (style.top !== topPx) style.top = topPx;
      if (style.width !== width) style.width = width;
      if (style.height !== height) style.height = height;

      el.__fujuClick = !!node.click;
      el.__fujuFocus = !!node.focus;
      el.__fujuSetValue = !!node.setValue;
      // Out of the page's tab order: Fuju moves the focus. Only what can take it is focusable.
      const tag = el.__fujuTag;
      const focusable = node.field === undefined && (top || node.focus || tag === 'button' || tag === 'input');
      if (focusable) {
        if (el.getAttribute('tabindex') !== '-1') el.setAttribute('tabindex', '-1');
      } else if (el.hasAttribute('tabindex')) {
        el.removeAttribute('tabindex');
      }

      if (node.field !== undefined) {
        const f = FujuDomWeb.fields.get(node.field);
        if (f && !f.disposed) {
          FujuDomWeb.applyFieldA11y(f, node.fieldAttrs || {}, node.focused, FujuDomWeb.a11yKey(w, node));
          w.a11ySeenFields.add(f.id);
          if (node.focused) w.a11yNextFocusedField = f;
        }
      } else if (node.focused) {
        if (!el.hasAttribute('data-fuju-focused')) el.setAttribute('data-fuju-focused', 'true');
        w.a11yNextFocused = el;
      }
      if (!node.focused && el.hasAttribute('data-fuju-focused')) el.removeAttribute('data-fuju-focused');
    },

    a11yReconcile(w, node, seen, top) {
      const key = FujuDomWeb.a11yKey(w, node);
      seen.add(key);
      let el = w.a11yNodes.get(key);
      if (el && (el.__fujuTag !== (node.tag || 'div') || el.__fujuType !== (node.type || '') ||
          el.__fujuField !== (node.field === undefined ? -1 : node.field))) {
        w.a11yStale.push(el); // its children move to the new element below; it goes once the focus is placed
        el = null;
      }
      if (!el) {
        el = FujuDomWeb.a11yCreate(w, node);
        w.a11yNodes.set(key, el);
      }
      FujuDomWeb.a11yUpdate(w, el, node, top);
      const children = [];
      if (node.children) {
        for (const child of node.children) children.push(FujuDomWeb.a11yReconcile(w, child, seen, false));
      }
      FujuDomWeb.a11yOrder(el, children);
      return el;
    },

    // Puts an element's children in order after its text, moving the others around the one that holds the focus:
    // moving that one would take the focus away.
    a11yOrder(parent, children) {
      let ref = parent.__fujuText ? parent.__fujuText.nextSibling : parent.firstChild;
      const focused = document.activeElement;
      for (const el of children) {
        if (ref === el) {
          ref = el.nextSibling;
          continue;
        }
        if (el.parentNode === parent && focused && el.contains(focused)) {
          const after = el.nextSibling;
          for (let n = ref; n && n !== el;) {
            const next = n.nextSibling;
            parent.insertBefore(n, after);
            n = next;
          }
          ref = el.nextSibling;
          continue;
        }
        parent.insertBefore(el, ref);
      }
      // What follows the last child is no longer in the tree; it goes when the focus is placed.
    },

    // An announcement goes into a live region the mirror keeps: a region added with its text is not announced.
    a11yAnnounce(w, root, announce) {
      if (!announce) return;
      const key = FujuDomWeb.a11yKey(w, announce);
      if (w.a11yAnnounced === key) return;
      w.a11yAnnounced = key;
      const live = announce.live === 'assertive' ? 'assertive' : 'polite';
      w.a11yLive = w.a11yLive || {};
      let region = w.a11yLive[live];
      if (!region) {
        region = document.createElement('div');
        region.setAttribute('aria-live', live);
        region.setAttribute('aria-atomic', 'true');
        region.style.cssText = 'position:absolute;left:0;top:0;width:1px;height:1px;overflow:hidden;';
        root.appendChild(region);
        w.a11yLive[live] = region;
      }
      region.textContent = '';
      setTimeout(() => { if (region.isConnected) region.textContent = announce.text || ''; }, 50);
    },

    a11ySync(w, data) {
      let root = w.a11yRoot;
      if (!root) {
        root = w.a11yRoot = FujuDomWeb.createA11yRoot(w);
        w.a11yNodes = new Map();
      }
      const hadFocus = FujuDomWeb.windowOwnsFocus(w);
      const seen = new Set();
      w.a11yStale = [];
      w.a11yNextFocused = null;
      w.a11yNextFocusedField = null;
      w.a11ySeenFields = new Set();
      const top = FujuDomWeb.a11yReconcile(w, data, seen, true);
      if (root.firstChild !== top) root.insertBefore(top, root.firstChild);
      w.a11yWindow = top;
      w.a11yFocusedField = w.a11yNextFocusedField;
      w.a11yFocused = w.a11yNextFocused || (w.a11yFocusedField ? null : top);
      // The fields of the window that no element of the tree is any longer lose what the mirror gave them.
      for (const f of FujuDomWeb.fields.values()) {
        if (f.rootWindowId === w.id && !w.a11ySeenFields.has(f.id) && (f.a11yAttrs || f.a11yKey)) FujuDomWeb.applyFieldA11y(f, null, false, null);
      }
      // The focus moves before anything is removed, so that it never falls to the page's body.
      if (hadFocus) FujuDomWeb.focusInput(w);
      for (const el of w.a11yStale) el.remove();
      w.a11yStale = [];
      for (const [key, el] of w.a11yNodes) {
        if (!seen.has(key)) {
          el.remove();
          w.a11yNodes.delete(key);
        }
      }
      if (hadFocus && !FujuDomWeb.windowOwnsFocus(w)) FujuDomWeb.focusInput(w, w.a11yFocusedField);
      FujuDomWeb.a11yAnnounce(w, root, data.announce);
      const active = document.activeElement;
      if (active === w.input || active === w.password) FujuDomWeb.exposeHiddenInput(w, active);
    },

    a11yDestroy(w) {
      if (!w.a11yRoot) return;
      const hadFocus = w.a11yRoot.contains(document.activeElement);
      w.a11yRoot.remove();
      w.a11yRoot = null;
      w.a11yNodes = new Map();
      w.a11yFocused = null;
      w.a11yFocusedField = null;
      w.a11yWindow = null;
      w.a11yLive = null;
      for (const f of FujuDomWeb.fields.values()) {
        if (f.rootWindowId === w.id) FujuDomWeb.applyFieldA11y(f, null, false, null);
      }
      if (hadFocus && !w.closed) FujuDomWeb.focusInput(w);
    },

    files: new Map(),
    nextFile: 1,
    fileRequests: new Set(),
    fileDatabase: null,

    keepFile(value) {
      const id = FujuDomWeb.nextFile++;
      FujuDomWeb.files.set(id, value);
      return id;
    },

    fileResult(request, status, make, drop) {
      FujuDomWeb.deliver(() => {
        if (!FujuDomWeb.fileRequests.delete(request)) {
          if (drop) drop();
          return;
        }
        let handle = 0, number = 0, text = '';
        if (make) ({ handle = 0, number = 0, text = '' } = make());
        if (text && !FujuDomWeb.writeStrings(text)) {
          status = -1;
          text = '';
        }
        FujuDomWeb.call(FujuDomWeb.FILE, request, status, handle, number, text.length);
      });
    },

    fileError(request, e) {
      const name = e && e.name;
      const status = name === 'NotAllowedError' || name === 'SecurityError' ? -2
        : name === 'NotFoundError' ? -3 : name === 'TypeMismatchError' ? -4 : -1;
      const message = String((e && e.message) || e || 'The file could not be used.');
      FujuDomWeb.fileResult(request, status, () => ({ text: message }));
    },

    fileItems(request, values) {
      FujuDomWeb.fileResult(request, 0, () => ({
        text: values.map((v) => (v.kind === 'directory' ? 'd' : v.kind === 'file' ? 'f' : 'b') + FujuDomWeb.keepFile(v) + '/' + v.name).join('\0'),
      }));
    },

    fileTask(request, step) {
      FujuDomWeb.fileRequests.add(request);
      Promise.resolve().then(step).catch((e) => FujuDomWeb.fileError(request, e));
    },

    fileHandle(id, kind) {
      const value = FujuDomWeb.files.get(id);
      if (!value || value.kind !== kind) throw new DOMException('The ' + kind + ' is no longer available.', 'NotFoundError');
      return value;
    },

    async permit(handle, mode) {
      if (!handle.queryPermission || (await handle.queryPermission({ mode })) === 'granted') return;
      if ((await handle.requestPermission({ mode })) !== 'granted') {
        throw new DOMException('The user did not allow access to ' + handle.name + '.', 'NotAllowedError');
      }
    },

    fileSettle(request, promise) {
      if (!request) {
        promise.catch(() => {});
        return;
      }
      FujuDomWeb.fileRequests.add(request);
      promise.then(() => FujuDomWeb.fileResult(request, 0), (e) => FujuDomWeb.fileError(request, e));
    },

    openFileDatabase(name) {
      if (!FujuDomWeb.fileDatabase) {
        FujuDomWeb.fileDatabase = new Promise((resolve, reject) => {
          const open = indexedDB.open(name, 1);
          open.onupgradeneeded = () => open.result.createObjectStore('handles');
          open.onsuccess = () => resolve(open.result);
          open.onerror = () => reject(open.error);
        });
        FujuDomWeb.fileDatabase.catch(() => { FujuDomWeb.fileDatabase = null; });
      }
      return FujuDomWeb.fileDatabase;
    },

    fileStore(database, mode, act) {
      return new Promise((resolve, reject) => {
        const transaction = database.transaction('handles', mode);
        const request = act(transaction.objectStore('handles'));
        transaction.oncomplete = () => resolve(request.result);
        transaction.onerror = () => reject(transaction.error);
        transaction.onabort = () => reject(transaction.error);
      });
    },

    rgbaCss(r, g, b, a) {
      if (a <= 0) return 'transparent';
      if (a >= 255) return 'rgb(' + r + ',' + g + ',' + b + ')';
      return 'rgba(' + r + ',' + g + ',' + b + ',' + (a / 255).toFixed(4) + ')';
    },

    rgbaUintCss(c) {
      const u = c >>> 0;
      return FujuDomWeb.rgbaCss((u >>> 24) & 255, (u >>> 16) & 255, (u >>> 8) & 255, u & 255);
    },

    updateFieldSelectionStyle(id, cssColor) {
      if (cssColor === null) FujuDomWeb.fieldStyleRules.delete(id);
      else FujuDomWeb.fieldStyleRules.set(id, cssColor);
      let el = FujuDomWeb.fieldStyleEl;
      if (!el && document.head) {
        el = document.createElement('style');
        el.id = 'fuju-field-styles';
        document.head.appendChild(el);
        FujuDomWeb.fieldStyleEl = el;
      }
      if (!el) return;
      let text = '';
      for (const [fid, color] of FujuDomWeb.fieldStyleRules) {
        text += '[data-fuju-field="' + fid + '"]::selection{background-color:' + color + ';}\n';
      }
      if (el.textContent !== text) el.textContent = text;
    },

    getFieldSelection(el) {
      let s = 0, e = 0;
      try {
        if (typeof el.selectionStart === 'number') s = el.selectionStart;
        if (typeof el.selectionEnd === 'number') e = el.selectionEnd;
      } catch (_) {
        const len = (el.value || '').length;
        return [len, len];
      }
      if (el.selectionDirection === 'backward') return [e, s];
      return [s, e];
    },

    createFieldElement(f, multiline) {
      const el = document.createElement(multiline ? 'textarea' : 'input');
      el.setAttribute('data-fuju-field', String(f.id));
      // The id the field's place in the accessibility mirror owns it by (aria-owns).
      el.id = 'fuju-field-' + f.id;
      el.__fujuKind = 'field';
      el.__fujuFieldId = f.id;
      el.__fujuRootWindowId = f.rootWindowId;
      el.setAttribute('autocomplete', 'off');
      el.setAttribute('autocorrect', 'off');
      el.setAttribute('autocapitalize', 'off');
      el.setAttribute('spellcheck', 'false');
      el.style.cssText = 'position:absolute;box-sizing:border-box;background:transparent;border:0;padding:0;margin:0;' +
        'outline:none;resize:none;pointer-events:auto;user-select:text;-webkit-user-select:text;' +
        (multiline ? 'overflow:auto;overscroll-behavior:contain;touch-action:pan-x pan-y;' : 'overflow:hidden;white-space:pre;');
      el.value = f.value;

      const on = (type, fn) => el.addEventListener(type, fn);
      on('keydown', (e) => {
        if (e.isComposing || e.keyCode === 229) return;
        const owner = FujuDomWeb.windows.get(f.rootWindowId);
        if (owner && !owner.closed) FujuDomWeb.key(owner, e, 0);
      });
      on('keyup', (e) => {
        if (!e.isComposing) {
          const owner = FujuDomWeb.windows.get(f.rootWindowId);
          if (owner && !owner.closed) FujuDomWeb.key(owner, e, 1);
        }
        FujuDomWeb.reportFieldSelection(f);
      });
      // A composition is reported as it starts, as each change of the composed text, and as it ends; the core keeps
      // it out of the bound value and the undo history until then.
      on('compositionstart', () => {
        if (f.disposed || f.composing || f.cancelling) return;
        FujuDomWeb.reportFieldDiff(f);
        f.composing = true;
        FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 3, 1, 0, 0));
      });
      on('input', () => { if (!f.cancelling) FujuDomWeb.reportFieldDiff(f); });
      on('compositionend', () => FujuDomWeb.endFieldComposition(f));
      on('select', () => FujuDomWeb.reportFieldSelection(f));
      on('mouseup', () => FujuDomWeb.reportFieldSelection(f));
      on('focus', () => {
        if (FujuDomWeb.applyingFrame || f.disposed) return;
        const owner = FujuDomWeb.windows.get(f.rootWindowId);
        if (owner && !owner.closed) FujuDomWeb.setFocus(owner, document.hasFocus());
        if (!f.suppressFocus) {
          f.focused = true;
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 2, 1, 0, 0));
        }
      });
      on('blur', () => {
        if (FujuDomWeb.applyingFrame || f.disposed) return;
        // A composition the blur cut short ends here if the browser did not end it first.
        FujuDomWeb.endFieldComposition(f);
        // The window's loss of focus comes first: the core then keeps the field focused for when the window is back.
        const owner = FujuDomWeb.windows.get(f.rootWindowId);
        if (owner && !owner.closed && !document.hasFocus()) FujuDomWeb.setFocus(owner, false);
        if (!f.suppressFocus) {
          f.focused = false;
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 2, 0, 0, 0));
        }
        queueMicrotask(() => {
          const owner = FujuDomWeb.windows.get(f.rootWindowId);
          if (owner && !owner.closed && !FujuDomWeb.windowOwnsFocus(owner)) FujuDomWeb.setFocus(owner, false);
        });
      });
      return el;
    },

    // Reports what the field holds at the end of its composition, then the end itself.
    endFieldComposition(f) {
      if (f.disposed || !f.composing) return;
      FujuDomWeb.reportFieldDiff(f);
      f.composing = false;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 3, 0, 0, 0));
    },

    reportFieldDiff(f) {
      if (f.disposed || f.suppressSelection) return;
      const el = f.el;
      const oldVal = f.value;
      const newVal = el.value;
      if (oldVal !== newVal) {
        let prefix = 0;
        const minLen = Math.min(oldVal.length, newVal.length);
        while (prefix < minLen && oldVal.charCodeAt(prefix) === newVal.charCodeAt(prefix)) prefix++;
        let suffix = 0;
        const maxSuffix = minLen - prefix;
        while (suffix < maxSuffix && oldVal.charCodeAt(oldVal.length - 1 - suffix) === newVal.charCodeAt(newVal.length - 1 - suffix)) suffix++;
        const removedLen = oldVal.length - prefix - suffix;
        const inserted = newVal.slice(prefix, newVal.length - suffix);
        f.value = newVal;
        const [anchor, caret] = FujuDomWeb.getFieldSelection(el);
        f.selStart = anchor;
        f.selEnd = caret;
        // The text is written to the scratch buffer when the call is made: a call queued behind another must not find
        // it overwritten.
        FujuDomWeb.deliver(() => {
          if (FujuDomWeb.writeStrings(inserted)) FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 0, prefix, removedLen, inserted.length);
        });
        const expectedCaret = prefix + inserted.length;
        if (!f.composing && (anchor !== expectedCaret || caret !== expectedCaret)) {
          FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 1, anchor, caret, 0));
        }
      } else {
        FujuDomWeb.reportFieldSelection(f);
      }
    },

    reportFieldSelection(f) {
      if (f.disposed || f.suppressSelection || f.composing || FujuDomWeb.applyingFrame || !f.el || !f.el.isConnected) return;
      const [anchor, caret] = FujuDomWeb.getFieldSelection(f.el);
      if (anchor === f.selStart && caret === f.selEnd) return;
      f.selStart = anchor;
      f.selEnd = caret;
      FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.TEXT_FIELD, f.id, 1, anchor, caret, 0));
    },

    // Moves the focus off a field that stops taking it (Fuju focused something else, or the field is going away or was
    // disabled) straight to its window (the mirror of what Fuju focused, or the window's mirror until the mirror says
    // what that is), so that the window never reports a loss of focus in between.
    // The core ends a composition it takes the focus from (and commits what was composed): the browser's, which the
    // blur ends, is neither reported nor echoed back.
    handFocusToWindow(f) {
      if (!f.el || document.activeElement !== f.el) return;
      const owner = FujuDomWeb.windows.get(f.rootWindowId);
      f.composing = false;
      f.suppressFocus = true;
      f.cancelling = true;
      try {
        if (owner && !owner.closed && document.hasFocus()) {
          FujuDomWeb.focusInput(owner, f);
          // Fuju's focus is another native field's (or is taken as it, until this frame's mirror says otherwise):
          // the window's element holds the focus, which the core then moves.
          if (document.activeElement === f.el) FujuDomWeb.focusWindowElement(owner);
        }
        if (document.activeElement === f.el) f.el.blur();
      } finally {
        f.cancelling = false;
        f.suppressFocus = false;
      }
    },

    setFieldSelectionDom(el, anchor, caret) {
      const len = (el.value || '').length;
      const a = Math.max(0, Math.min(len, anchor));
      const c = Math.max(0, Math.min(len, caret));
      const start = Math.min(a, c);
      const end = Math.max(a, c);
      const dir = c < a ? 'backward' : 'forward';
      try {
        if (typeof el.setSelectionRange === 'function' && (el.selectionStart !== start || el.selectionEnd !== end)) {
          el.setSelectionRange(start, end, dir);
        }
      } catch (_) { }
    },

    // The input type and keyboard of a field's purpose (TextInputPurpose). Only types that keep the selection API
    // (setSelectionRange, selectionStart) are used: an email or number field has none, so those stay text fields and
    // ask for their keyboard with inputmode.
    applyFieldPurpose(el, purpose) {
      if (el.tagName === 'INPUT') {
        const targetType = purpose === 2 ? 'password'
          : purpose === 4 ? 'tel'
          : purpose === 6 ? 'url'
          : purpose === 7 ? 'search'
          : 'text';
        if (el.type !== targetType) el.type = targetType;
      }
      el.setAttribute('inputmode', FujuDomWeb.INPUT_MODES[purpose] || 'text');
    },

    radiiCss(tl, tr, br, bl) {
      if (tl === 0 && tr === 0 && br === 0 && bl === 0) return '0px';
      return tl + 'px ' + tr + 'px ' + br + 'px ' + bl + 'px';
    },

    // Styles and attributes the reconciler writes are remembered on the element and compared there: reading a style
    // back from the element would make the browser serialise it, and it seldom reads back as written.
    setStyle(el, prop, value) {
      const cache = el.__fujuStyles || (el.__fujuStyles = Object.create(null));
      if (cache[prop] === value) return;
      cache[prop] = value;
      el.style[prop] = value;
    },

    setAttr(el, name, value) {
      const cache = el.__fujuAttrs || (el.__fujuAttrs = Object.create(null));
      if (cache[name] === value) return;
      cache[name] = value;
      if (value === null) el.removeAttribute(name);
      else el.setAttribute(name, value);
    },

    // 'clip' where the browser has it: unlike 'hidden' it makes no scroll container, so focusing a field inside cannot
    // scroll the content.
    overflowClip: null,
    clipValue() {
      if (FujuDomWeb.overflowClip === null) {
        FujuDomWeb.overflowClip = (typeof CSS !== 'undefined' && CSS.supports && CSS.supports('overflow', 'clip')) ? 'clip' : 'hidden';
      }
      return FujuDomWeb.overflowClip;
    },

    // Decodes UTF-16 by length: a NUL character is part of the text, not its end.
    utf16(pointer, length) {
      if (length <= 0) return '';
      const base = pointer >> 1;
      if (length <= 1024) return String.fromCharCode.apply(null, HEAPU16.subarray(base, base + length));
      let s = '';
      for (let i = 0; i < length; i += 1024) {
        s += String.fromCharCode.apply(null, HEAPU16.subarray(base + i, base + Math.min(length, i + 1024)));
      }
      return s;
    },

    dropNodeElement(w, el) {
      if (!el) return;
      if (el.__fujuNodeId) w.nodes.delete(el.__fujuNodeId);
      const children = el.children;
      for (let i = 0; i < children.length; i++) {
        FujuDomWeb.dropNodeElement(w, children[i]);
      }
    },

    pruneChildren(w, container, keepCount) {
      void w;
      while (container.children.length > keepCount) {
        const last = container.lastElementChild;
        if (!last) break;
        last.remove();
      }
    },

    // The base style of a text span. Kerning, ligatures and contextual alternates are on, as HarfRust shapes with
    // them; the browser neither picks an optical size nor resizes text on its own; tabs never reach a span. Glyphs
    // advance by the font's unhinted widths, as HarfRust's do: Chromium on Linux otherwise rounds each glyph's hinted
    // advance to a whole pixel, which moves the glyphs inside a span by several pixels from where HarfRust put them.
    TEXT_CSS: 'position:absolute;white-space:pre;line-height:0;width:max-content;pointer-events:none;' +
      'user-select:none;-webkit-user-select:none;font-kerning:normal;font-variant-ligatures:normal;' +
      'font-feature-settings:normal;font-optical-sizing:none;-webkit-text-size-adjust:100%;text-size-adjust:100%;' +
      'text-rendering:geometricPrecision;',

    // The distance from the top of a text span to its baseline, measured once per font and size with an empty
    // inline-block, which sits on the baseline.
    baselineProbe: null,
    baselineOffsetCache: new Map(),
    getBaselineOffset(cssFamily, weight, italic, fontSize, lang) {
      const key = (italic ? '1|' : '0|') + weight + '|' + fontSize + '|' + lang + '|' + cssFamily;
      let offset = FujuDomWeb.baselineOffsetCache.get(key);
      if (offset !== undefined) return offset;
      if (!document.body) return fontSize * 0.8;
      let probe = FujuDomWeb.baselineProbe;
      if (!probe || !probe.host.isConnected) {
        const host = document.createElement('div');
        host.setAttribute('aria-hidden', 'true');
        host.style.cssText = 'position:absolute;left:-10000px;top:0;width:0;height:0;overflow:hidden;visibility:hidden;pointer-events:none;';
        const span = document.createElement('span');
        span.style.cssText = FujuDomWeb.TEXT_CSS + 'left:0;top:0;';
        span.textContent = 'Hg';
        const mark = document.createElement('span');
        mark.style.cssText = 'display:inline-block;width:0;height:0;';
        span.appendChild(mark);
        host.appendChild(span);
        document.body.appendChild(host);
        probe = FujuDomWeb.baselineProbe = { host, span, mark };
      }
      const s = probe.span.style;
      s.fontFamily = cssFamily;
      s.fontSize = fontSize + 'px';
      s.fontWeight = String(weight);
      s.fontStyle = italic ? 'italic' : 'normal';
      if (lang) probe.span.lang = lang;
      else probe.span.removeAttribute('lang');
      offset = probe.mark.getBoundingClientRect().top - probe.span.getBoundingClientRect().top;
      if (!Number.isFinite(offset)) offset = fontSize * 0.8;
      if (FujuDomWeb.baselineOffsetCache.size >= 512) FujuDomWeb.baselineOffsetCache.clear();
      FujuDomWeb.baselineOffsetCache.set(key, offset);
      return offset;
    },

    // Text spans are made as wide as HarfRust laid them out. Each new span's width is measured after its frame, once
    // per content (and per set of loaded fonts): a span whose characters are each one glyph and do not join is spread
    // with letter-spacing, any other is scaled horizontally.
    fontEpoch: 0,
    widthCorrections: new Map(),
    measureQueue: [],

    queueMeasure(el) {
      if (!el.__fujuQueued) {
        el.__fujuQueued = true;
        FujuDomWeb.measureQueue.push(el);
      }
    },

    applyCorrection(el, correction) {
      if (correction && correction.ls !== undefined) {
        FujuDomWeb.setStyle(el, 'letterSpacing', correction.ls + 'px');
        FujuDomWeb.setStyle(el, 'paddingRight', '0px');
        FujuDomWeb.setStyle(el, 'transform', 'none');
      } else if (correction && correction.pad !== undefined) {
        FujuDomWeb.setStyle(el, 'letterSpacing', 'normal');
        FujuDomWeb.setStyle(el, 'paddingRight', correction.pad + 'px');
        FujuDomWeb.setStyle(el, 'transform', 'none');
      } else if (correction && correction.sx !== undefined) {
        FujuDomWeb.setStyle(el, 'letterSpacing', 'normal');
        FujuDomWeb.setStyle(el, 'paddingRight', '0px');
        FujuDomWeb.setStyle(el, 'transformOrigin', '0 0');
        FujuDomWeb.setStyle(el, 'transform', 'scaleX(' + correction.sx + ')');
      } else {
        FujuDomWeb.setStyle(el, 'letterSpacing', 'normal');
        FujuDomWeb.setStyle(el, 'paddingRight', '0px');
        FujuDomWeb.setStyle(el, 'transform', 'none');
      }
    },

    // Each span keeps the width the browser gave it before any correction (__fujuNatural), which the verification
    // scripts compare with HarfRust's.
    measureSpans() {
      const queue = FujuDomWeb.measureQueue;
      if (queue.length === 0) return;
      FujuDomWeb.measureQueue = [];
      const pending = [];
      for (const el of queue) {
        el.__fujuQueued = false;
        const info = el.__fujuText;
        if (!info || !el.isConnected || !(info.expected > 0)) continue;
        const key = FujuDomWeb.fontEpoch + '|' + el.__fujuKey;
        const known = FujuDomWeb.widthCorrections.get(key);
        if (known !== undefined) {
          el.__fujuNatural = known.natural;
          FujuDomWeb.applyCorrection(el, known.correction);
          continue;
        }
        FujuDomWeb.applyCorrection(el, null);
        pending.push(el, key);
      }
      if (pending.length === 0) return;
      // The used width, which no transform around the span (a node shown scaled) changes.
      const widths = [];
      for (let i = 0; i < pending.length; i += 2) {
        widths.push(parseFloat(getComputedStyle(pending[i]).width));
      }
      for (let i = 0; i < pending.length; i += 2) {
        const el = pending[i];
        const natural = widths[i >> 1];
        if (!(natural > 0)) continue;
        const info = el.__fujuText;
        const diff = info.expected - natural;
        let correction = null;
        if (Math.abs(diff) > 0.1) {
          // A cluster of synthetic bold that letter-spacing would break apart (a ligature) keeps its glyphs and is
          // made wider after them: it is one cluster, so nothing inside it moves.
          correction = info.safe && info.chars > 0
            ? { ls: diff / info.chars }
            : info.cluster && diff > 0
              ? { pad: diff }
              : { sx: Math.min(2, Math.max(0.5, info.expected / natural)) };
        }
        if (FujuDomWeb.widthCorrections.size >= 4096) FujuDomWeb.widthCorrections.clear();
        FujuDomWeb.widthCorrections.set(pending[i + 1], { natural, correction });
        el.__fujuNatural = natural;
        FujuDomWeb.applyCorrection(el, correction);
      }
    },

    // A font finished loading: spans already shown are measured again and put back on their baselines.
    fontsChanged() {
      FujuDomWeb.fontEpoch++;
      FujuDomWeb.widthCorrections.clear();
      FujuDomWeb.baselineOffsetCache.clear();
      const surfaces = [...FujuDomWeb.windows.values(), ...FujuDomWeb.popups.values()];
      for (const w of surfaces) {
        if (w.closed || !w.surface) continue;
        for (const el of w.surface.querySelectorAll('.fuju-text')) {
          const b = el.__fujuBaseline;
          if (b) {
            const offset = FujuDomWeb.getBaselineOffset(b.family, b.weight, b.italic, b.size, b.lang);
            FujuDomWeb.setStyle(el, 'top', (b.y - offset) + 'px');
          }
          FujuDomWeb.queueMeasure(el);
        }
      }
      FujuDomWeb.measureSpans();
    },

    reconcileElement(parentFrame, kind, tag, isSvg) {
      const parent = parentFrame.el;
      const existing = parent.children[parentFrame.cursor];
      if (existing && existing.__fujuKind === kind) {
        parentFrame.cursor++;
        return existing;
      }
      const el = isSvg
        ? document.createElementNS('http://www.w3.org/2000/svg', tag)
        : document.createElement(tag);
      el.__fujuKind = kind;
      if (kind !== 'node' && kind !== 'clip' && kind !== 'clip-path' && kind !== 'layer' && kind !== 'transform' && kind !== 'field') {
        el.setAttribute('aria-hidden', 'true');
      }
      if (existing) {
        if (existing.__fujuKind === 'node' || existing.__fujuKind === 'field') parent.insertBefore(el, existing);
        else parent.replaceChild(el, existing);
      } else {
        parent.appendChild(el);
      }
      parentFrame.cursor++;
      return el;
    },

    reconcileNodeElement(w, parentFrame, id) {
      const parent = parentFrame.el;
      const existing = parent.children[parentFrame.cursor];
      let el = w.nodes.get(id);
      if (!el) {
        el = document.createElement('div');
        el.className = 'fuju-node';
        el.__fujuKind = 'node';
        el.__fujuNodeId = id;
        el.style.cssText = 'position:absolute;overflow:visible;pointer-events:none;user-select:none;-webkit-user-select:none;';
        w.nodes.set(id, el);
      }
      if (existing !== el) {
        if (existing) parent.insertBefore(el, existing);
        else parent.appendChild(el);
      }
      parentFrame.cursor++;
      return el;
    },

    // Applies one frame and returns whether it could. A frame that throws part way leaves the surface as it got: the
    // failure is logged once, and every frame is refused until one that starts with a reset, which the sink sends next.
    applyFrame(surfaceId, opsPtr, opsLength, stringsPtr, stringChars) {
      const w = FujuDomWeb.windows.get(surfaceId) || FujuDomWeb.popups.get(surfaceId);
      if (!w || w.closed || !w.surface || opsLength <= 0) return true;
      if (w.needsReset && HEAPU8[opsPtr] !== FujuDomWeb.OP_RESET) return false;
      if (!w.nodes) {
        w.nodes = new Map();
        w.nodes.set(0, w.surface);
      }

      const prevActive = document.activeElement;
      const restoreNativeField = FujuDomWeb.isNativeFieldTarget(prevActive) && w.element && w.element.contains(prevActive);
      const prevField = restoreNativeField ? FujuDomWeb.fields.get(prevActive.__fujuFieldId) : null;
      const prevSelStart = restoreNativeField && typeof prevActive.selectionStart === 'number' ? prevActive.selectionStart : null;
      const prevSelEnd = restoreNativeField && typeof prevActive.selectionEnd === 'number' ? prevActive.selectionEnd : null;

      let applied = false;
      FujuDomWeb.applyingFrame = true;
      try {
        FujuDomWeb.readFrame(w, opsPtr, opsLength, stringsPtr, stringChars);
        applied = true;
        w.needsReset = false;
      } catch (e) {
        w.needsReset = true;
        if (!w.frameErrorLogged) {
          w.frameErrorLogged = true;
          console.error('Fuju: a frame could not be applied; the window is painted again in full.', e);
        }
      } finally {
        FujuDomWeb.applyingFrame = false;
      }

      if (applied) FujuDomWeb.measureSpans();

      if (restoreNativeField && prevActive.isConnected && document.activeElement !== prevActive) {
        if (prevField) prevField.suppressFocus = true;
        if (prevField) prevField.suppressSelection = true;
        prevActive.focus({ preventScroll: true });
        if (prevSelStart !== null && prevSelEnd !== null && typeof prevActive.setSelectionRange === 'function') {
          try { prevActive.setSelectionRange(prevSelStart, prevSelEnd); } catch (_) { }
        }
        if (prevField) prevField.suppressSelection = false;
        if (prevField) prevField.suppressFocus = false;
      }
      return applied;
    },

    // Reads a frame the way DomPaintSink writes it (Presentation/DomPaintSink.cs); anything else throws.
    readFrame(w, opsPtr, opsLength, stringsPtr, stringChars) {
      const dv = new DataView(HEAPU8.buffer);
      const end = opsPtr + opsLength;
      const readString = (offset, length) => {
        if (length === 0) return '';
        if (length < 0 || offset < 0 || offset + length > stringChars || stringsPtr === 0) throw new Error('Frame string out of range');
        return FujuDomWeb.utf16(stringsPtr + (offset << 1), length);
      };
      const clip = FujuDomWeb.clipValue();

      // A kept frame is a node whose own elements stay as they are: only the nodes begun inside it are visited.
      const stack = [{ el: w.surface, cursor: 0, ox: 0, oy: 0, kept: false }];
      const stats = { bytes: opsLength, chars: stringChars, begun: 0, kept: 0, retained: 0, contentOps: 0 };
      let p = opsPtr;

      while (p < end) {
        const op = HEAPU8[p++];
        const top = stack[stack.length - 1];
        if (top.kept && op !== FujuDomWeb.OP_BEGIN_NODE && op !== FujuDomWeb.OP_KEEP_NODE && op !== FujuDomWeb.OP_END_NODE &&
            op !== FujuDomWeb.OP_DROP_NODE && op !== FujuDomWeb.OP_RELEASE_BITMAP && op !== FujuDomWeb.OP_RELEASE_GLYPH_IMAGE &&
            op !== FujuDomWeb.OP_DEFINE_GLYPH_IMAGE) {
          throw new Error('Frame op ' + op + ' inside a kept node');
        }
        if (op >= FujuDomWeb.OP_FILL_QUAD && op !== FujuDomWeb.OP_DROP_NODE && op !== FujuDomWeb.OP_RELEASE_BITMAP &&
            op !== FujuDomWeb.OP_RELEASE_GLYPH_IMAGE && op !== FujuDomWeb.OP_DEFINE_GLYPH_IMAGE && op !== FujuDomWeb.OP_KEEP_NODE) {
          stats.contentOps++;
        }
        switch (op) {
        case FujuDomWeb.OP_RESET: {
          w.surface.replaceChildren();
          w.nodes.clear();
          w.nodes.set(0, w.surface);
          if (w.glyphImages) w.glyphImages.clear();
          stack.length = 1;
          top.cursor = 0;
          break;
        }
        case FujuDomWeb.OP_FRAME_CLEAR: {
          const r = HEAPU8[p++], g = HEAPU8[p++], b = HEAPU8[p++], a = HEAPU8[p++];
          FujuDomWeb.setStyle(w.surface, 'backgroundColor', FujuDomWeb.rgbaCss(r, g, b, a));
          break;
        }
        case FujuDomWeb.OP_BEGIN_NODE: {
          const id = dv.getInt32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const testOff = dv.getInt32(p, true); p += 4;
          const testLen = dv.getInt32(p, true); p += 4;
          stats.begun++;
          // In a kept node the child is where it was; elsewhere it is placed at the parent's cursor.
          const el = top.kept ? FujuDomWeb.knownNode(w, id) : FujuDomWeb.reconcileNodeElement(w, top, id);
          if (!top.kept) {
            FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          }
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          FujuDomWeb.setAttr(el, 'data-fuju-testid', testLen > 0 ? readString(testOff, testLen) : null);
          stack.push({ el, cursor: 0, ox: 0, oy: 0, kept: false });
          break;
        }
        case FujuDomWeb.OP_KEEP_NODE: {
          const id = dv.getInt32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          stats.kept++;
          const el = top.kept ? FujuDomWeb.knownNode(w, id) : FujuDomWeb.reconcileNodeElement(w, top, id);
          if (!top.kept) {
            if (!w.nodes.has(id) || !el.__fujuPainted) throw new Error('Kept node ' + id + ' is unknown');
            FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          }
          stack.push({ el, cursor: 0, ox: 0, oy: 0, kept: true });
          break;
        }
        case FujuDomWeb.OP_END_NODE: {
          if (stack.length <= 1) throw new Error('EndNode without a node');
          const finished = stack.pop();
          if (!finished.kept) {
            FujuDomWeb.pruneChildren(w, finished.el, finished.cursor);
            finished.el.__fujuPainted = true;
          }
          break;
        }
        case FujuDomWeb.OP_RETAIN_NODE: {
          const id = dv.getInt32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          if (!w.nodes.has(id)) throw new Error('Retained node ' + id + ' is unknown');
          stats.retained++;
          const el = FujuDomWeb.reconcileNodeElement(w, top, id);
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          break;
        }
        case FujuDomWeb.OP_DROP_NODE: {
          const id = dv.getInt32(p, true); p += 4;
          const dropped = w.nodes.get(id);
          if (dropped) {
            FujuDomWeb.dropNodeElement(w, dropped);
            dropped.remove();
          }
          break;
        }
        case FujuDomWeb.OP_FILL_QUAD: {
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const bgR = HEAPU8[p++], bgG = HEAPU8[p++], bgB = HEAPU8[p++], bgA = HEAPU8[p++];
          const bdR = HEAPU8[p++], bdG = HEAPU8[p++], bdB = HEAPU8[p++], bdA = HEAPU8[p++];
          const bwL = dv.getFloat32(p, true); p += 4;
          const bwT = dv.getFloat32(p, true); p += 4;
          const bwR = dv.getFloat32(p, true); p += 4;
          const bwB = dv.getFloat32(p, true); p += 4;
          const rTL = dv.getFloat32(p, true); p += 4;
          const rTR = dv.getFloat32(p, true); p += 4;
          const rBR = dv.getFloat32(p, true); p += 4;
          const rBL = dv.getFloat32(p, true); p += 4;

          const el = FujuDomWeb.reconcileElement(top, 'quad', 'div', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-quad';
            el.style.cssText = 'position:absolute;box-sizing:border-box;pointer-events:none;user-select:none;-webkit-user-select:none;';
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          FujuDomWeb.setStyle(el, 'backgroundColor', FujuDomWeb.rgbaCss(bgR, bgG, bgB, bgA));
          if (bdA > 0 && (bwL > 0 || bwT > 0 || bwR > 0 || bwB > 0)) {
            FujuDomWeb.setStyle(el, 'borderStyle', 'solid');
            FujuDomWeb.setStyle(el, 'borderColor', FujuDomWeb.rgbaCss(bdR, bdG, bdB, bdA));
            FujuDomWeb.setStyle(el, 'borderWidth', bwT + 'px ' + bwR + 'px ' + bwB + 'px ' + bwL + 'px');
          } else {
            FujuDomWeb.setStyle(el, 'borderStyle', 'none');
            FujuDomWeb.setStyle(el, 'borderWidth', '0px');
          }
          FujuDomWeb.setStyle(el, 'borderRadius', FujuDomWeb.radiiCss(rTL, rTR, rBR, rBL));
          break;
        }
        case FujuDomWeb.OP_DRAW_SHADOW: {
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const rTL = dv.getFloat32(p, true); p += 4;
          const rTR = dv.getFloat32(p, true); p += 4;
          const rBR = dv.getFloat32(p, true); p += 4;
          const rBL = dv.getFloat32(p, true); p += 4;
          const offX = dv.getFloat32(p, true); p += 4;
          const offY = dv.getFloat32(p, true); p += 4;
          const blur = dv.getFloat32(p, true); p += 4;
          const spread = dv.getFloat32(p, true); p += 4;
          const r = HEAPU8[p++], g = HEAPU8[p++], b = HEAPU8[p++], a = HEAPU8[p++];
          const inset = HEAPU8[p++] !== 0;

          const el = FujuDomWeb.reconcileElement(top, 'shadow', 'div', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-shadow';
            el.style.cssText = 'position:absolute;background:transparent;pointer-events:none;user-select:none;-webkit-user-select:none;';
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          FujuDomWeb.setStyle(el, 'borderRadius', FujuDomWeb.radiiCss(rTL, rTR, rBR, rBL));
          FujuDomWeb.setStyle(el, 'boxShadow', (inset ? 'inset ' : '') + offX + 'px ' + offY + 'px ' + blur + 'px ' + spread + 'px ' + FujuDomWeb.rgbaCss(r, g, b, a));
          break;
        }
        case FujuDomWeb.OP_DRAW_UNDERLINE: {
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const r = HEAPU8[p++], g = HEAPU8[p++], b = HEAPU8[p++], a = HEAPU8[p++];
          const wavy = HEAPU8[p++] !== 0;
          const colorCss = FujuDomWeb.rgbaCss(r, g, b, a);
          if (!wavy) {
            const el = FujuDomWeb.reconcileElement(top, 'underline', 'div', false);
            if (!el.__fujuStyled) {
              el.className = 'fuju-underline';
              el.style.cssText = 'position:absolute;pointer-events:none;user-select:none;-webkit-user-select:none;';
              el.__fujuStyled = true;
            }
            FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
            FujuDomWeb.setStyle(el, 'width', width + 'px');
            FujuDomWeb.setStyle(el, 'height', Math.max(1, height) + 'px');
            FujuDomWeb.setStyle(el, 'backgroundColor', colorCss);
          } else {
            const svg = FujuDomWeb.reconcileElement(top, 'underline-wavy', 'svg', true);
            if (!svg.__fujuStyled) {
              svg.setAttribute('class', 'fuju-underline-wavy');
              svg.style.cssText = 'position:absolute;overflow:visible;pointer-events:none;';
              const path = document.createElementNS('http://www.w3.org/2000/svg', 'path');
              path.setAttribute('fill', 'none');
              svg.appendChild(path);
              svg.__fujuPath = path;
              svg.__fujuStyled = true;
            }
            const strokeW = Math.max(1, height * 0.55);
            const waveH = Math.max(3, height * 2);
            FujuDomWeb.setStyle(svg, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(svg, 'top', (y - top.oy - strokeW) + 'px');
            FujuDomWeb.setStyle(svg, 'width', width + 'px');
            FujuDomWeb.setStyle(svg, 'height', waveH + 'px');
            const path = svg.__fujuPath;
            const shape = width + '|' + height;
            if (svg.__fujuShape !== shape) {
              svg.__fujuShape = shape;
              const period = Math.max(4, waveH * 1.4);
              const half = period * 0.5;
              const amp = waveH * 0.4;
              const midY = waveH * 0.5;
              let d = 'M 0 ' + midY.toFixed(2);
              for (let cur = 0, step = 0; cur < width; cur += half, step++) {
                const next = Math.min(width, cur + half);
                const cpY = (step & 1) === 0 ? midY - amp : midY + amp;
                d += ' Q ' + ((cur + next) * 0.5).toFixed(2) + ' ' + cpY.toFixed(2) + ' ' + next.toFixed(2) + ' ' + midY.toFixed(2);
              }
              path.setAttribute('d', d);
            }
            FujuDomWeb.setAttr(path, 'stroke', colorCss);
            FujuDomWeb.setAttr(path, 'stroke-width', strokeW.toFixed(2));
          }
          break;
        }
        case FujuDomWeb.OP_PUSH_CLIP: {
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const rTL = dv.getFloat32(p, true); p += 4;
          const rTR = dv.getFloat32(p, true); p += 4;
          const rBR = dv.getFloat32(p, true); p += 4;
          const rBL = dv.getFloat32(p, true); p += 4;
          const el = FujuDomWeb.reconcileElement(top, 'clip', 'div', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-clip';
            el.style.cssText = 'position:absolute;pointer-events:none;overflow:' + clip + ';';
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          FujuDomWeb.setStyle(el, 'borderRadius', FujuDomWeb.radiiCss(rTL, rTR, rBR, rBL));
          stack.push({ el, cursor: 0, ox: x, oy: y, kept: false });
          break;
        }
        // A path clip is an element as large as the path's bounds whose clip-path is an SVG clipPath (userSpaceOnUse:
        // its units are the element's pixels, from its top-left corner) holding the path, placed as a drawn path is and
        // filled by its rule. The clipPath's <svg> is the element's first child, before what the clip holds. A clip-path
        // makes the element a backdrop root: a backdrop blur inside blurs only what is inside.
        case FujuDomWeb.OP_PUSH_CLIP_PATH: {
          const pathKey = dv.getInt32(p, true); p += 4;
          const dOff = dv.getInt32(p, true); p += 4;
          const dLen = dv.getInt32(p, true); p += 4;
          const fillRule = HEAPU8[p++] === 1 ? 'evenodd' : 'nonzero';
          const originX = dv.getFloat32(p, true); p += 4;
          const originY = dv.getFloat32(p, true); p += 4;
          const scale = dv.getFloat32(p, true); p += 4;
          const mirrorAxis = dv.getFloat32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const el = FujuDomWeb.reconcileElement(top, 'clip-path', 'div', false);
          if (!el.__fujuStyled) {
            const ns = 'http://www.w3.org/2000/svg';
            const id = 'fuju-clip-' + (++FujuDomWeb.nextClipId);
            el.className = 'fuju-clip-path';
            el.style.cssText = 'position:absolute;pointer-events:none;overflow:visible;clip-path:url(#' + id + ');';
            const svg = document.createElementNS(ns, 'svg');
            svg.setAttribute('aria-hidden', 'true');
            svg.style.cssText = 'position:absolute;width:0;height:0;overflow:hidden;';
            const clipPathEl = document.createElementNS(ns, 'clipPath');
            clipPathEl.setAttribute('id', id);
            clipPathEl.setAttribute('clipPathUnits', 'userSpaceOnUse');
            const pathEl = document.createElementNS(ns, 'path');
            clipPathEl.appendChild(pathEl);
            svg.appendChild(clipPathEl);
            el.appendChild(svg);
            el.__fujuPath = pathEl;
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          const pathEl = el.__fujuPath;
          const dx = originX - x, dy = originY - y;
          FujuDomWeb.setAttr(pathEl, 'transform', Number.isFinite(mirrorAxis)
            ? 'translate(' + (dx + 2 * mirrorAxis * scale) + ',' + dy + ') scale(' + (-scale) + ',' + scale + ')'
            : 'translate(' + dx + ',' + dy + ') scale(' + scale + ')');
          FujuDomWeb.setAttr(pathEl, 'clip-rule', fillRule);
          if (pathKey === 0 || el.__fujuPathKey !== pathKey) {
            el.__fujuPathKey = pathKey;
            FujuDomWeb.setAttr(pathEl, 'd', readString(dOff, dLen));
          }
          stack.push({ el, cursor: 1, ox: x, oy: y, kept: false });
          break;
        }
        case FujuDomWeb.OP_POP_CLIP:
        case FujuDomWeb.OP_POP_LAYER:
        case FujuDomWeb.OP_POP_TRANSFORM: {
          if (stack.length <= 1) throw new Error('Pop without a push');
          const finished = stack.pop();
          FujuDomWeb.pruneChildren(w, finished.el, finished.cursor);
          break;
        }
        case FujuDomWeb.OP_PUSH_LAYER: {
          const flags = HEAPU8[p++];
          const opacity = dv.getFloat32(p, true); p += 4;
          const hasBounds = (flags & 1) !== 0;
          let x = top.ox, y = top.oy, width = 0, height = 0, rTL = 0, rTR = 0, rBR = 0, rBL = 0;
          if (hasBounds) {
            x = dv.getFloat32(p, true); p += 4;
            y = dv.getFloat32(p, true); p += 4;
            width = dv.getFloat32(p, true); p += 4;
            height = dv.getFloat32(p, true); p += 4;
            rTL = dv.getFloat32(p, true); p += 4;
            rTR = dv.getFloat32(p, true); p += 4;
            rBR = dv.getFloat32(p, true); p += 4;
            rBL = dv.getFloat32(p, true); p += 4;
          }
          let backdropBlur = 0, contentBlur = 0;
          if ((flags & 2) !== 0) { backdropBlur = dv.getFloat32(p, true); p += 4; }
          if ((flags & 4) !== 0) { contentBlur = dv.getFloat32(p, true); p += 4; }

          const el = FujuDomWeb.reconcileElement(top, 'layer', 'div', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-layer';
            el.style.cssText = 'position:absolute;pointer-events:none;';
            el.__fujuStyled = true;
          }
          if (hasBounds) {
            FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
            FujuDomWeb.setStyle(el, 'width', width + 'px');
            FujuDomWeb.setStyle(el, 'height', height + 'px');
            FujuDomWeb.setStyle(el, 'overflow', clip);
            FujuDomWeb.setStyle(el, 'borderRadius', FujuDomWeb.radiiCss(rTL, rTR, rBR, rBL));
          } else {
            FujuDomWeb.setStyle(el, 'left', '0px');
            FujuDomWeb.setStyle(el, 'top', '0px');
            FujuDomWeb.setStyle(el, 'width', contentBlur > 0 ? '100%' : '0px');
            FujuDomWeb.setStyle(el, 'height', contentBlur > 0 ? '100%' : '0px');
            FujuDomWeb.setStyle(el, 'overflow', 'visible');
            FujuDomWeb.setStyle(el, 'borderRadius', '0px');
          }
          FujuDomWeb.setStyle(el, 'opacity', opacity >= 1 ? '1' : opacity.toFixed(4));
          const bd = backdropBlur > 0 ? 'blur(' + backdropBlur.toFixed(2) + 'px)' : 'none';
          const ct = contentBlur > 0 ? 'blur(' + contentBlur.toFixed(2) + 'px)' : 'none';
          FujuDomWeb.setStyle(el, 'backdropFilter', bd);
          FujuDomWeb.setStyle(el, 'webkitBackdropFilter', bd);
          FujuDomWeb.setStyle(el, 'filter', ct);
          stack.push({ el, cursor: 0, ox: hasBounds ? x : top.ox, oy: hasBounds ? y : top.oy, kept: false });
          break;
        }
        case FujuDomWeb.OP_PUSH_TRANSFORM: {
          const tx = dv.getFloat32(p, true); p += 4;
          const ty = dv.getFloat32(p, true); p += 4;
          const scale = dv.getFloat32(p, true); p += 4;
          const px = dv.getFloat32(p, true); p += 4;
          const py = dv.getFloat32(p, true); p += 4;
          const el = FujuDomWeb.reconcileElement(top, 'transform', 'div', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-transform';
            el.style.cssText = 'position:absolute;left:0;top:0;width:0;height:0;overflow:visible;pointer-events:none;';
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'transformOrigin', (px - top.ox) + 'px ' + (py - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'transform', 'translate(' + tx + 'px,' + ty + 'px) scale(' + scale + ')');
          stack.push({ el, cursor: 0, ox: top.ox, oy: top.oy, kept: false });
          break;
        }
        case FujuDomWeb.OP_DRAW_GLYPH_SPAN: {
          const x = dv.getFloat32(p, true); p += 4;
          const baselineY = dv.getFloat32(p, true); p += 4;
          const fontSize = dv.getFloat32(p, true); p += 4;
          const expectedAdvance = dv.getFloat32(p, true); p += 4;
          const r = HEAPU8[p++], g = HEAPU8[p++], b = HEAPU8[p++], a = HEAPU8[p++];
          const flags = HEAPU8[p++];
          const weight = dv.getInt32(p, true); p += 4;
          const famOff = dv.getInt32(p, true); p += 4;
          const famLen = dv.getInt32(p, true); p += 4;
          const langOff = dv.getInt32(p, true); p += 4;
          const langLen = dv.getInt32(p, true); p += 4;
          const txtOff = dv.getInt32(p, true); p += 4;
          const txtLen = dv.getInt32(p, true); p += 4;

          const cssFamily = famLen > 0 ? readString(famOff, famLen) : 'sans-serif';
          const lang = readString(langOff, langLen);
          const text = readString(txtOff, txtLen);
          const rtl = (flags & 1) !== 0;
          const italic = (flags & 2) !== 0;

          const el = FujuDomWeb.reconcileElement(top, 'text', 'span', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-text';
            el.style.cssText = FujuDomWeb.TEXT_CSS;
            el.__fujuStyled = true;
          }
          const key = cssFamily + '|' + weight + '|' + flags + '|' + fontSize + '|' + lang + '|' + expectedAdvance + '|' + text;
          if (el.__fujuKey !== key) {
            el.__fujuKey = key;
            const synBold = (flags & 4) !== 0;
            const synItalic = (flags & 8) !== 0;
            FujuDomWeb.setStyle(el, 'fontFamily', cssFamily);
            FujuDomWeb.setStyle(el, 'fontSize', fontSize + 'px');
            FujuDomWeb.setStyle(el, 'fontWeight', String(weight));
            FujuDomWeb.setStyle(el, 'fontStyle', italic ? 'italic' : 'normal');
            FujuDomWeb.setStyle(el, 'fontSynthesis', (synBold && synItalic) ? 'weight style' : synBold ? 'weight' : synItalic ? 'style' : 'none');
            FujuDomWeb.setStyle(el, 'direction', rtl ? 'rtl' : 'ltr');
            FujuDomWeb.setStyle(el, 'unicodeBidi', rtl ? 'bidi-override' : 'normal');
            FujuDomWeb.setAttr(el, 'lang', lang || null);
            if (el.textContent !== text) el.textContent = text;
            el.__fujuText = { expected: expectedAdvance, safe: (flags & 16) !== 0, chars: text.length, syntheticBold: synBold, browserFont: (flags & 32) !== 0, cluster: (flags & 64) !== 0 };
            FujuDomWeb.queueMeasure(el);
          }
          const offset = FujuDomWeb.getBaselineOffset(cssFamily, weight, italic, fontSize, lang);
          const base = el.__fujuBaseline || (el.__fujuBaseline = {});
          base.family = cssFamily; base.weight = weight; base.italic = italic; base.size = fontSize; base.lang = lang; base.y = baselineY - top.oy;
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (baselineY - top.oy - offset) + 'px');
          FujuDomWeb.setStyle(el, 'color', FujuDomWeb.rgbaCss(r, g, b, a));
          // What HarfRust laid the span out as, for the verification scripts.
          el.__fujuAdvance = expectedAdvance;
          el.__fujuBaselineY = baselineY;
          break;
        }
        case FujuDomWeb.OP_DEFINE_GLYPH_IMAGE: {
          const id = dv.getInt32(p, true); p += 4;
          const pxW = dv.getInt32(p, true); p += 4;
          const pxH = dv.getInt32(p, true); p += 4;
          const byteLen = dv.getInt32(p, true); p += 4;
          if (pxW <= 0 || pxH <= 0 || byteLen !== pxW * pxH * 4 || p + byteLen > end) throw new Error('Bad glyph image ' + id);
          if (!w.glyphImages) w.glyphImages = new Map();
          w.glyphImages.set(id, new ImageData(new Uint8ClampedArray(HEAPU8.slice(p, p + byteLen).buffer), pxW, pxH));
          p += byteLen;
          break;
        }
        case FujuDomWeb.OP_DRAW_GLYPH_IMAGE: {
          const id = dv.getInt32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const image = w.glyphImages && w.glyphImages.get(id);
          if (!image) throw new Error('Glyph image ' + id + ' is unknown');
          const el = FujuDomWeb.reconcileElement(top, 'glyph-image', 'canvas', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-glyph-image';
            el.style.cssText = 'position:absolute;pointer-events:none;user-select:none;-webkit-user-select:none;';
            el.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(el, 'left', (x - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (y - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', width + 'px');
          FujuDomWeb.setStyle(el, 'height', height + 'px');
          if (el.__fujuImage !== image) {
            el.__fujuImage = image;
            if (el.width !== image.width) el.width = image.width;
            if (el.height !== image.height) el.height = image.height;
            const ctx = el.getContext('2d');
            if (ctx) ctx.putImageData(image, 0, 0);
          }
          break;
        }
        case FujuDomWeb.OP_RELEASE_GLYPH_IMAGE: {
          const id = dv.getInt32(p, true); p += 4;
          if (w.glyphImages) w.glyphImages.delete(id);
          break;
        }
        case FujuDomWeb.OP_DRAW_PATH: {
          const pathKey = dv.getInt32(p, true); p += 4;
          const dOff = dv.getInt32(p, true); p += 4;
          const dLen = dv.getInt32(p, true); p += 4;
          const fillRule = HEAPU8[p++] === 1 ? 'evenodd' : 'nonzero';
          const originX = dv.getFloat32(p, true); p += 4;
          const originY = dv.getFloat32(p, true); p += 4;
          const scale = dv.getFloat32(p, true); p += 4;
          const mirrorAxis = dv.getFloat32(p, true); p += 4;
          const brushKind = HEAPU8[p++];
          const isStroke = HEAPU8[p++] !== 0;

          let strokeWidth = 0, strokeJoin = 0, strokeCap = 0, miterLimit = 4;
          if (isStroke) {
            strokeWidth = dv.getFloat32(p, true); p += 4;
            strokeJoin = HEAPU8[p++];
            strokeCap = HEAPU8[p++];
            miterLimit = dv.getFloat32(p, true); p += 4;
          }

          let solidCss = 'none';
          let gP0 = 0, gP1 = 0, gP2 = 0, gP3 = 0, gP4 = 0, gP5 = 0;
          let stops = null;
          if (brushKind === 0) {
            const r = HEAPU8[p++], g = HEAPU8[p++], b = HEAPU8[p++], a = HEAPU8[p++];
            solidCss = FujuDomWeb.rgbaCss(r, g, b, a);
          } else {
            if (brushKind === 1) {
              gP0 = dv.getFloat32(p, true); p += 4;
              gP1 = dv.getFloat32(p, true); p += 4;
              gP2 = dv.getFloat32(p, true); p += 4;
              gP3 = dv.getFloat32(p, true); p += 4;
            } else if (brushKind === 2) {
              gP0 = dv.getFloat32(p, true); p += 4;
              gP1 = dv.getFloat32(p, true); p += 4;
              gP2 = dv.getFloat32(p, true); p += 4;
              gP3 = dv.getFloat32(p, true); p += 4;
              gP4 = dv.getFloat32(p, true); p += 4;
              gP5 = dv.getFloat32(p, true); p += 4;
            } else {
              throw new Error('Unknown brush ' + brushKind);
            }
            const stopCount = dv.getInt32(p, true); p += 4;
            if (stopCount < 0 || p + stopCount * 8 > end) throw new Error('Bad gradient stops');
            stops = [];
            for (let s = 0; s < stopCount; s++) {
              const offset = dv.getFloat32(p, true); p += 4;
              const sr = HEAPU8[p++], sg = HEAPU8[p++], sb = HEAPU8[p++], sa = HEAPU8[p++];
              stops.push([offset, sr, sg, sb, sa]);
            }
          }

          const svg = FujuDomWeb.reconcileElement(top, 'svg', 'svg', true);
          if (!svg.__fujuStyled) {
            const ns = 'http://www.w3.org/2000/svg';
            svg.setAttribute('class', 'fuju-svg');
            svg.style.cssText = 'position:absolute;width:1px;height:1px;overflow:visible;pointer-events:none;user-select:none;-webkit-user-select:none;';
            const gEl = document.createElementNS(ns, 'g');
            const pathEl = document.createElementNS(ns, 'path');
            gEl.appendChild(pathEl);
            svg.appendChild(gEl);
            svg.__fujuG = gEl;
            svg.__fujuPath = pathEl;
            svg.__fujuStyled = true;
          }
          FujuDomWeb.setStyle(svg, 'left', (originX - top.ox) + 'px');
          FujuDomWeb.setStyle(svg, 'top', (originY - top.oy) + 'px');

          const gEl = svg.__fujuG;
          const pathEl = svg.__fujuPath;
          FujuDomWeb.setAttr(gEl, 'transform', Number.isFinite(mirrorAxis)
            ? 'translate(' + (2 * mirrorAxis * scale) + ',0) scale(' + (-scale) + ',' + scale + ')'
            : scale !== 1 ? 'scale(' + scale + ')' : null);

          let paintValue = solidCss;
          if (stops) {
            const ns = 'http://www.w3.org/2000/svg';
            if (!svg.__fujuGradId) svg.__fujuGradId = 'fuju-g-' + (++FujuDomWeb.nextGradId);
            let defs = svg.__fujuDefs;
            if (!defs) {
              defs = document.createElementNS(ns, 'defs');
              svg.insertBefore(defs, gEl);
              svg.__fujuDefs = defs;
            }
            const tag = brushKind === 1 ? 'linearGradient' : 'radialGradient';
            let grad = defs.firstChild;
            if (!grad || grad.tagName !== tag) {
              grad = document.createElementNS(ns, tag);
              grad.setAttribute('id', svg.__fujuGradId);
              grad.setAttribute('gradientUnits', 'userSpaceOnUse');
              defs.replaceChildren(grad);
            }
            if (brushKind === 1) {
              FujuDomWeb.setAttr(grad, 'x1', String(gP0));
              FujuDomWeb.setAttr(grad, 'y1', String(gP1));
              FujuDomWeb.setAttr(grad, 'x2', String(gP2));
              FujuDomWeb.setAttr(grad, 'y2', String(gP3));
            } else {
              FujuDomWeb.setAttr(grad, 'cx', '0');
              FujuDomWeb.setAttr(grad, 'cy', '0');
              FujuDomWeb.setAttr(grad, 'r', '1');
              FujuDomWeb.setAttr(grad, 'gradientTransform', 'matrix(' + gP0 + ' ' + gP1 + ' ' + gP2 + ' ' + gP3 + ' ' + gP4 + ' ' + gP5 + ')');
            }
            for (let s = 0; s < stops.length; s++) {
              let stopEl = grad.children[s];
              if (!stopEl) {
                stopEl = document.createElementNS(ns, 'stop');
                grad.appendChild(stopEl);
              }
              const st = stops[s];
              FujuDomWeb.setAttr(stopEl, 'offset', String(st[0]));
              FujuDomWeb.setAttr(stopEl, 'stop-color', 'rgb(' + st[1] + ',' + st[2] + ',' + st[3] + ')');
              FujuDomWeb.setAttr(stopEl, 'stop-opacity', (st[4] / 255).toFixed(4));
            }
            while (grad.children.length > stops.length) grad.lastElementChild.remove();
            paintValue = 'url(#' + svg.__fujuGradId + ')';
          } else if (svg.__fujuDefs) {
            svg.__fujuDefs.remove();
            svg.__fujuDefs = null;
          }

          // A path with a key is the same path wherever the key is: its data is read only when the key changes.
          if (pathKey === 0 || svg.__fujuPathKey !== pathKey) {
            svg.__fujuPathKey = pathKey;
            FujuDomWeb.setAttr(pathEl, 'd', readString(dOff, dLen));
          }
          if (isStroke) {
            FujuDomWeb.setAttr(pathEl, 'fill', 'none');
            FujuDomWeb.setAttr(pathEl, 'fill-rule', null);
            FujuDomWeb.setAttr(pathEl, 'stroke', paintValue);
            FujuDomWeb.setAttr(pathEl, 'stroke-width', String(strokeWidth));
            FujuDomWeb.setAttr(pathEl, 'stroke-linejoin', strokeJoin === 1 ? 'round' : strokeJoin === 2 ? 'bevel' : 'miter');
            FujuDomWeb.setAttr(pathEl, 'stroke-linecap', strokeCap === 1 ? 'round' : strokeCap === 2 ? 'square' : 'butt');
            FujuDomWeb.setAttr(pathEl, 'stroke-miterlimit', String(miterLimit));
          } else {
            FujuDomWeb.setAttr(pathEl, 'fill', paintValue);
            FujuDomWeb.setAttr(pathEl, 'fill-rule', fillRule);
            FujuDomWeb.setAttr(pathEl, 'stroke', null);
            FujuDomWeb.setAttr(pathEl, 'stroke-width', null);
            FujuDomWeb.setAttr(pathEl, 'stroke-linejoin', null);
            FujuDomWeb.setAttr(pathEl, 'stroke-linecap', null);
            FujuDomWeb.setAttr(pathEl, 'stroke-miterlimit', null);
          }
          break;
        }
        case FujuDomWeb.OP_DRAW_IMAGE: {
          const bitmapId = dv.getInt32(p, true); p += 4;
          const sx = dv.getFloat32(p, true); p += 4;
          const sy = dv.getFloat32(p, true); p += 4;
          const sw = dv.getFloat32(p, true); p += 4;
          const sh = dv.getFloat32(p, true); p += 4;
          const dx = dv.getFloat32(p, true); p += 4;
          const dy = dv.getFloat32(p, true); p += 4;
          const dw = dv.getFloat32(p, true); p += 4;
          const dh = dv.getFloat32(p, true); p += 4;
          const rTL = dv.getFloat32(p, true); p += 4;
          const rTR = dv.getFloat32(p, true); p += 4;
          const rBR = dv.getFloat32(p, true); p += 4;
          const rBL = dv.getFloat32(p, true); p += 4;
          const tR = HEAPU8[p++], tG = HEAPU8[p++], tB = HEAPU8[p++], tA = HEAPU8[p++];
          const nearest = HEAPU8[p++] !== 0;

          const el = FujuDomWeb.reconcileElement(top, 'image', 'canvas', false);
          if (!el.__fujuStyled) {
            el.className = 'fuju-image';
            el.style.cssText = 'position:absolute;pointer-events:none;user-select:none;-webkit-user-select:none;';
            el.__fujuStyled = true;
          }
          const dpr = window.devicePixelRatio || 1;
          const cw = Math.max(1, Math.round(dw * dpr));
          const ch = Math.max(1, Math.round(dh * dpr));
          FujuDomWeb.setStyle(el, 'left', (dx - top.ox) + 'px');
          FujuDomWeb.setStyle(el, 'top', (dy - top.oy) + 'px');
          FujuDomWeb.setStyle(el, 'width', dw + 'px');
          FujuDomWeb.setStyle(el, 'height', dh + 'px');
          FujuDomWeb.setStyle(el, 'borderRadius', FujuDomWeb.radiiCss(rTL, rTR, rBR, rBL));
          FujuDomWeb.setStyle(el, 'imageRendering', nearest ? 'pixelated' : 'auto');
          FujuDomWeb.setStyle(el, 'opacity', tA >= 255 ? '1' : (tA / 255).toFixed(4));

          // The source canvas is part of the key: a bitmap id given out again is a new canvas. The canvas counts its
          // uploads, and an upload redraws the elements that show it.
          // The sink sends a bitmap's pixels before the frame that first draws it; a canvas made here is filled by them.
          if (!w.bitmaps) w.bitmaps = new Map();
          let srcCanvas = w.bitmaps.get(bitmapId);
          if (!srcCanvas) {
            srcCanvas = document.createElement('canvas');
            w.bitmaps.set(bitmapId, srcCanvas);
          }
          el.__fujuImage = { sx, sy, sw, sh, cw, ch, tR, tG, tB, nearest };
          const imgKey = sx + '|' + sy + '|' + sw + '|' + sh + '|' + cw + '|' + ch + '|' + tR + '|' + tG + '|' + tB + '|' + (nearest ? 1 : 0);
          if (el.__fujuImgKey !== imgKey || el.__fujuSource !== srcCanvas || el.__fujuDrawn !== srcCanvas.__fujuUploads) {
            if (el.__fujuSource && el.__fujuSource !== srcCanvas && el.__fujuSource.__fujuUsers) el.__fujuSource.__fujuUsers.delete(el);
            el.__fujuImgKey = imgKey;
            el.__fujuSource = srcCanvas;
            (srcCanvas.__fujuUsers || (srcCanvas.__fujuUsers = new Set())).add(el);
            FujuDomWeb.drawImageElement(el);
          }
          break;
        }
        case FujuDomWeb.OP_RELEASE_BITMAP: {
          const bitmapId = dv.getInt32(p, true); p += 4;
          if (w.bitmaps) w.bitmaps.delete(bitmapId);
          break;
        }
        case FujuDomWeb.OP_PLACE_TEXT_FIELD: {
          const fieldId = dv.getInt32(p, true); p += 4;
          const x = dv.getFloat32(p, true); p += 4;
          const y = dv.getFloat32(p, true); p += 4;
          const width = dv.getFloat32(p, true); p += 4;
          const height = dv.getFloat32(p, true); p += 4;
          const f = FujuDomWeb.fields.get(fieldId);
          if (f && !f.disposed && f.el) {
            const parent = top.el;
            const existing = parent.children[top.cursor];
            if (existing !== f.el) {
              if (existing) parent.insertBefore(f.el, existing);
              else parent.appendChild(f.el);
            }
            top.cursor++;
            FujuDomWeb.setStyle(f.el, 'left', (x - top.ox) + 'px');
            FujuDomWeb.setStyle(f.el, 'top', (y - top.oy) + 'px');
            FujuDomWeb.setStyle(f.el, 'width', Math.max(1, width) + 'px');
            FujuDomWeb.setStyle(f.el, 'height', Math.max(1, height) + 'px');
            if (f.pendingFocus && f.el.isConnected && document.activeElement !== f.el) {
              f.pendingFocus = false;
              f.suppressFocus = true;
              f.suppressSelection = true;
              f.el.focus({ preventScroll: true });
              FujuDomWeb.setFieldSelectionDom(f.el, f.selStart, f.selEnd);
              f.suppressSelection = false;
              f.suppressFocus = false;
            }
          }
          break;
        }
        default:
          throw new Error('Unknown frame op ' + op + ' at ' + (p - 1 - opsPtr));
        }
        if (p > end) throw new Error('Frame op ' + op + ' read past the end');
      }

      if (stack.length !== 1) throw new Error('Frame ended inside ' + (stack.length - 1) + ' pushes');
      FujuDomWeb.pruneChildren(w, w.surface, stack[0].cursor);
      // What the last frame held, for the verification scripts: its size, and how many nodes were begun, kept and
      // retained, and how many ops drew or bracketed content.
      w.surface.__fujuFrameStats = stats;
      if (FujuDomWeb.frameLog) FujuDomWeb.frameLog.push(Object.assign({ surface: w.id }, stats));
    },

    // The element of a node the page holds, where a kept node's child already is.
    drawImageElement(el) {
      const srcCanvas = el.__fujuSource;
      const m = el.__fujuImage;
      el.__fujuDrawn = srcCanvas.__fujuUploads;
      if (el.width !== m.cw) el.width = m.cw;
      if (el.height !== m.ch) el.height = m.ch;
      const ctx = el.getContext('2d');
      if (!ctx) return;
      ctx.globalCompositeOperation = 'source-over';
      ctx.clearRect(0, 0, m.cw, m.ch);
      ctx.imageSmoothingEnabled = !m.nearest;
      ctx.drawImage(srcCanvas, m.sx, m.sy, m.sw, m.sh, 0, 0, m.cw, m.ch);
      if (m.tR !== 255 || m.tG !== 255 || m.tB !== 255) {
        ctx.globalCompositeOperation = 'multiply';
        ctx.fillStyle = 'rgb(' + m.tR + ',' + m.tG + ',' + m.tB + ')';
        ctx.fillRect(0, 0, m.cw, m.ch);
        ctx.globalCompositeOperation = 'destination-in';
        ctx.drawImage(srcCanvas, m.sx, m.sy, m.sw, m.sh, 0, 0, m.cw, m.ch);
        ctx.globalCompositeOperation = 'source-over';
      }
    },

    knownNode(w, id) {
      const el = w.nodes.get(id);
      if (!el || !el.__fujuPainted) throw new Error('Node ' + id + ' inside a kept node is unknown');
      return el;
    },
  },

  fuju_domweb_init__deps: ['$FujuDomWeb'],
  fuju_domweb_init: (callbacks, count, scratch, scratchChars) => {
    FujuDomWeb.callbacks = [];
    for (let i = 0; i < count; i++) {
      const pointer = HEAPU32[(callbacks >> 2) + i];
      FujuDomWeb.callbacks.push({{{ makeDynCall('v', 'pointer') }}});
    }
    FujuDomWeb.scratch = scratch;
    FujuDomWeb.scratchChars = scratchChars;
    FujuDomWeb.channel = new MessageChannel();
    FujuDomWeb.channel.port1.onmessage = () => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.POSTED));
    document.addEventListener('copy', (e) => FujuDomWeb.onCopy(e));
    document.addEventListener('cut', (e) => FujuDomWeb.onCopy(e));
    document.addEventListener('selectionchange', () => {
      const active = document.activeElement;
      if (!active || !FujuDomWeb.isNativeFieldTarget(active)) return;
      const f = FujuDomWeb.fields.get(active.__fujuFieldId);
      if (f) FujuDomWeb.reportFieldSelection(f);
    });
    let resizePending = false;
    window.addEventListener('resize', () => {
      if (resizePending) return;
      resizePending = true;
      requestAnimationFrame(() => {
        resizePending = false;
        for (const w of FujuDomWeb.windows.values()) FujuDomWeb.onResize(w, null);
        FujuDomWeb.pushAllInsets();
      });
    });
    window.addEventListener('orientationchange', () => requestAnimationFrame(() => FujuDomWeb.pushAllInsets()));
    if (window.visualViewport) {
      window.visualViewport.addEventListener('resize', () => FujuDomWeb.pushAllInsets());
      window.visualViewport.addEventListener('scroll', () => FujuDomWeb.pushAllInsets());
    }
    window.addEventListener('pointerdown', (e) => FujuDomWeb.handleGlobalPointerDown(e), true);
    for (const name of ['fullscreenchange', 'webkitfullscreenchange', 'fullscreenerror', 'webkitfullscreenerror']) {
      document.addEventListener(name, () => FujuDomWeb.onFullScreenChange());
    }
    window.addEventListener('blur', () => { for (const w of FujuDomWeb.windows.values()) FujuDomWeb.setFocus(w, false); });
    window.addEventListener('focus', () => {
      const active = document.activeElement;
      const nothing = !active || active === document.body || active === document.documentElement;
      for (const w of FujuDomWeb.windows.values()) {
        if (w.closed || w.isPopup) continue;
        if (FujuDomWeb.windowOwnsFocus(w)) {
          FujuDomWeb.setFocus(w, true);
        } else if (w.deactivated && nothing) {
          // The page has the focus again and no element of it does (the browser gave it to none): the window that had
          // it takes it. Fuju gives a focused native field the page's focus again as it hears of the activation; any
          // other focused element's mirror takes it here.
          FujuDomWeb.setFocus(w, true);
          const now = document.activeElement;
          if (!now || now === document.body || now === document.documentElement) FujuDomWeb.focusInput(w);
        }
      }
    });
    FujuDomWeb.onCopy = (e) => {
      if (FujuDomWeb.pendingCopy === null) return;
      e.clipboardData.setData('text/plain', FujuDomWeb.pendingCopy);
      if (FujuDomWeb.pendingCopyHtml !== null) e.clipboardData.setData('text/html', FujuDomWeb.pendingCopyHtml);
      e.preventDefault();
    };
    let flags = 0;
    if (globalThis.isSecureContext) flags |= 1;
    if (FujuDomWeb.isApple()) flags |= 2;
    // A page under test can ask the sinks to check what they keep, or to send everything, and to log each frame.
    const debug = globalThis.FujuDomWebDebug;
    if (debug && debug.contentHint === 'verify') flags |= 4;
    if (debug && debug.contentHint === 'ignore') flags |= 8;
    if (debug && debug.frameLog) FujuDomWeb.frameLog = debug.frameLog;
    if (debug && debug.exposeApi) debug.api = FujuDomWeb;
    return flags;
  },

  fuju_domweb_window_create__deps: ['$FujuDomWeb'],
  fuju_domweb_window_create: (id, title, titleLength, width, height, flags, metrics) => FujuDomWeb.guard(() => {
    const main = (flags & 1) !== 0;
    const element = document.createElement('div');
    element.className = main ? 'fuju-window fuju-main-window' : 'fuju-window fuju-secondary-window';
    element.setAttribute('data-fuju-window-id', String(id));
    if (main) {
      element.style.cssText = 'position:absolute;inset:0;overflow:hidden;overflow:clip;';
      const host = FujuDomWeb.hostElement();
      if (getComputedStyle(host).position === 'static') host.style.position = 'relative';
      host.appendChild(element);
      document.title = FujuDomWeb.text(title, titleLength);
    } else {
      element.style.cssText = 'position:fixed;left:50%;top:50%;transform:translate(-50%,-50%);overflow:hidden;overflow:clip;' +
        'width:' + width + 'px;height:' + height + 'px;max-width:100vw;max-height:100vh;' +
        'box-shadow:0 8px 32px rgba(0,0,0,.35);z-index:' + (1000 + id) + ';';
      element.setAttribute('aria-label', FujuDomWeb.text(title, titleLength));
      FujuDomWeb.layer().appendChild(element);
    }
    const w = {
      id, element, surface: null, closed: false, isPopup: false, main, cursor: 0, frameRequested: false, frameHandle: 0, delayTimer: 0, metrics: null,
      focused: false, composing: false, discardComposition: false, compositionJustEnded: false,
      lastComposition: null, lastSelection: 0, lastSelectionLength: 0, lastDeleteKeyAt: 0,
      textInput: { active: false, purpose: 0 }, lastInsets: null, deactivated: false,
      a11yRoot: null, a11yNodes: new Map(), a11yFocused: null, a11yFocusedField: null, a11yWindow: null, a11yNextFocused: null,
      a11yNextFocusedField: null, a11yStale: [], a11ySeenFields: new Set(), a11yAnnounced: null, a11yLive: null,
    };
    FujuDomWeb.windows.set(id, w);
    w.input = FujuDomWeb.createInput(w, 'textarea');
    w.password = FujuDomWeb.createInput(w, 'input');
    FujuDomWeb.createSurface(w);
    const m = FujuDomWeb.measure(w, null);
    w.metrics = m;
    FujuDomWeb.watchScale(w);
    if ((flags & 2) === 0) FujuDomWeb.focusInput(w);
    w.focused = document.hasFocus() && FujuDomWeb.windowOwnsFocus(w);
    const out = metrics >> 3;
    HEAPF64[out] = m.cssWidth;
    HEAPF64[out + 1] = m.cssHeight;
    HEAPF64[out + 2] = m.pxWidth;
    HEAPF64[out + 3] = m.pxHeight;
    HEAPF64[out + 4] = m.dpr;
    HEAPF64[out + 5] = w.focused ? 1 : 0;
    queueMicrotask(() => FujuDomWeb.pushInsetsForWindow(w));
  }),

  fuju_domweb_window_destroy__deps: ['$FujuDomWeb'],
  fuju_domweb_window_destroy: (id) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (!w) return;
    w.closed = true;
    if (w.delayTimer) { clearTimeout(w.delayTimer); w.delayTimer = 0; }
    if (w.frameHandle) cancelAnimationFrame(w.frameHandle);
    w.observer.disconnect();
    if (w.scaleQuery) w.scaleQuery.removeEventListener('change', w.onScale);
    if (w.a11yRoot) { w.a11yRoot.remove(); w.a11yRoot = null; }
    if (w.bitmaps) w.bitmaps.clear();
    if (w.glyphImages) w.glyphImages.clear();
    w.element.remove();
    FujuDomWeb.windows.delete(id);
  }),

  fuju_domweb_window_request_frame__deps: ['$FujuDomWeb'],
  fuju_domweb_window_request_frame: (id) => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || w.closed) return;
    if (w.delayTimer) { clearTimeout(w.delayTimer); w.delayTimer = 0; }
    if (w.frameRequested) return;
    w.frameRequested = true;
    w.frameHandle = requestAnimationFrame((time) => FujuDomWeb.runFrame(w, time));
  },

  fuju_domweb_window_request_frame_after__deps: ['$FujuDomWeb'],
  fuju_domweb_window_request_frame_after: (id, delayMs) => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || w.closed) return;
    if (w.delayTimer) { clearTimeout(w.delayTimer); w.delayTimer = 0; }
    w.delayTimer = setTimeout(() => {
      w.delayTimer = 0;
      if (!w.closed && !w.frameRequested) {
        w.frameRequested = true;
        w.frameHandle = requestAnimationFrame((time) => FujuDomWeb.runFrame(w, time));
      }
    }, Math.max(0, delayMs));
  },

  fuju_domweb_window_viewport_rect__deps: ['$FujuDomWeb'],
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

  fuju_domweb_popup_create__deps: ['$FujuDomWeb'],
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

  fuju_domweb_popup_move__deps: ['$FujuDomWeb'],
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

  fuju_domweb_popup_show__deps: ['$FujuDomWeb'],
  fuju_domweb_popup_show: (id) => {
    const w = FujuDomWeb.popups.get(id);
    if (w && !w.closed) w.element.style.visibility = 'visible';
  },

  fuju_domweb_popup_destroy__deps: ['$FujuDomWeb'],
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

  fuju_domweb_apply_frame__deps: ['$FujuDomWeb'],
  fuju_domweb_apply_frame: (surfaceId, opsPtr, opsLength, stringsPtr, stringChars) => FujuDomWeb.guard(() => {
    return FujuDomWeb.applyFrame(surfaceId, opsPtr, opsLength, stringsPtr, stringChars) ? 1 : 0;
  }),

  fuju_domweb_bitmap_upload__deps: ['$FujuDomWeb'],
  fuju_domweb_bitmap_upload: (surfaceId, bitmapId, width, height, pixelsPtr, byteLen) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(surfaceId) || FujuDomWeb.popups.get(surfaceId);
    if (!w || w.closed || width <= 0 || height <= 0 || byteLen < width * height * 4) return;
    if (!w.bitmaps) w.bitmaps = new Map();
    let canvas = w.bitmaps.get(bitmapId);
    if (!canvas) {
      canvas = document.createElement('canvas');
      w.bitmaps.set(bitmapId, canvas);
    }
    if (canvas.width !== width) canvas.width = width;
    if (canvas.height !== height) canvas.height = height;
    const ctx = canvas.getContext('2d');
    if (!ctx) return;
    const total = width * height * 4;
    const out = new Uint8ClampedArray(total);
    const src = HEAPU8.subarray(pixelsPtr, pixelsPtr + total);
    for (let i = 0; i < total; i += 4) {
      const a = src[i + 3];
      if (a === 255 || a === 0) {
        out[i] = src[i];
        out[i + 1] = src[i + 1];
        out[i + 2] = src[i + 2];
        out[i + 3] = a;
      } else {
        const half = a >> 1;
        out[i] = Math.min(255, ((src[i] * 255 + half) / a) | 0);
        out[i + 1] = Math.min(255, ((src[i + 1] * 255 + half) / a) | 0);
        out[i + 2] = Math.min(255, ((src[i + 2] * 255 + half) / a) | 0);
        out[i + 3] = a;
      }
    }
    ctx.putImageData(new ImageData(out, width, height), 0, 0);
    canvas.__fujuUploads = (canvas.__fujuUploads || 0) + 1;
    // New pixels for a bitmap already shown: every element showing it is drawn again, whether or not a node draws it
    // in the frame that follows.
    if (canvas.__fujuUsers) {
      for (const el of canvas.__fujuUsers) {
        if (!el.isConnected || el.__fujuSource !== canvas) canvas.__fujuUsers.delete(el);
        else if (el.__fujuDrawn !== canvas.__fujuUploads) FujuDomWeb.drawImageElement(el);
      }
    }
  }),

  fuju_domweb_textfield_create__deps: ['$FujuDomWeb'],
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

  fuju_domweb_textfield_update__deps: ['$FujuDomWeb'],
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

    const cssFamily = familyLen > 0 ? FujuDomWeb.text(familyPtr, familyLen) : 'sans-serif';
    const lang = langLen > 0 ? FujuDomWeb.text(langPtr, langLen) : '';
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

  fuju_domweb_textfield_set_text__deps: ['$FujuDomWeb'],
  fuju_domweb_textfield_set_text: (id, textPtr, length) => FujuDomWeb.guard(() => {
    const f = FujuDomWeb.fields.get(id);
    if (!f || f.disposed || !f.el) return;
    const text = FujuDomWeb.text(textPtr, length);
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

  fuju_domweb_textfield_set_selection__deps: ['$FujuDomWeb'],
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

  fuju_domweb_textfield_set_focused__deps: ['$FujuDomWeb'],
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

  fuju_domweb_textfield_destroy__deps: ['$FujuDomWeb'],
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

  fuju_domweb_storage_get__deps: ['$FujuDomWeb'],
  fuju_domweb_storage_get: (keyPtr, keyLen) => {
    try {
      const val = globalThis.localStorage ? globalThis.localStorage.getItem(FujuDomWeb.text(keyPtr, keyLen)) : null;
      if (val === null) return -1;
      if (!FujuDomWeb.writeStrings(val)) return -1;
      return val.length;
    } catch (_) {
      return -1;
    }
  },

  fuju_domweb_storage_set__deps: ['$FujuDomWeb'],
  fuju_domweb_storage_set: (keyPtr, keyLen, valPtr, valLen) => {
    try {
      if (globalThis.localStorage) globalThis.localStorage.setItem(FujuDomWeb.text(keyPtr, keyLen), FujuDomWeb.text(valPtr, valLen));
    } catch (_) { }
  },

  fuju_domweb_storage_remove__deps: ['$FujuDomWeb'],
  fuju_domweb_storage_remove: (keyPtr, keyLen) => {
    try {
      if (globalThis.localStorage) globalThis.localStorage.removeItem(FujuDomWeb.text(keyPtr, keyLen));
    } catch (_) { }
  },

  fuju_domweb_a11y_sync__deps: ['$FujuDomWeb'],
  fuju_domweb_a11y_sync: (id, jsonPtr, jsonLen) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || w.closed) return;
    FujuDomWeb.a11ySync(w, JSON.parse(FujuDomWeb.text(jsonPtr, jsonLen)));
  }),

  fuju_domweb_a11y_destroy__deps: ['$FujuDomWeb'],
  fuju_domweb_a11y_destroy: (id) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (w) FujuDomWeb.a11yDestroy(w);
  }),

  fuju_domweb_window_set_title__deps: ['$FujuDomWeb'],
  fuju_domweb_window_set_title: (id, title, titleLength) => {
    const w = FujuDomWeb.windows.get(id);
    if (!w) return;
    const text = FujuDomWeb.text(title, titleLength);
    if (w.element.classList.contains('fuju-main-window')) document.title = text;
    else w.element.setAttribute('aria-label', text);
  },

  fuju_domweb_window_set_state__deps: ['$FujuDomWeb'],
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

  fuju_domweb_window_set_cursor__deps: ['$FujuDomWeb'],
  fuju_domweb_window_set_cursor: (id, shape) => {
    const w = FujuDomWeb.windows.get(id);
    if (!w || !w.surface) return;
    w.cursor = shape >= 0 && shape < FujuDomWeb.CURSORS.length ? shape : 0;
    w.surface.style.cursor = FujuDomWeb.CURSORS[w.cursor];
  },

  fuju_domweb_window_set_text_input__deps: ['$FujuDomWeb'],
  fuju_domweb_window_set_text_input: (id, active, purpose, x, y, width, height) => FujuDomWeb.guard(() => {
    const w = FujuDomWeb.windows.get(id);
    if (!w) return;
    const was = w.textInput;
    const target = active && purpose === 2 ? w.password : w.input;
    for (const input of [w.input, w.password]) {
      input.style.left = x + 'px';
      input.style.top = y + 'px';
      input.style.width = Math.max(1, width) + 'px';
      input.style.height = Math.max(1, height) + 'px';
    }
    if (was.active === !!active && was.purpose === purpose) return;
    if (w.composing) {
      w.discardComposition = true;
      const hadFocus = document.activeElement === w.input || document.activeElement === w.password;
      w.input.blur();
      w.password.blur();
      w.composing = false;
      if (hadFocus) FujuDomWeb.focusHiddenInput(w, target);
      w.discardComposition = false;
    }
    w.textInput = { active: !!active, purpose };
    for (const input of [w.input, w.password]) {
      input.value = '';
      input.readOnly = !active;
      input.setAttribute('inputmode', active ? FujuDomWeb.INPUT_MODES[purpose] || 'text' : 'none');
      if (active && purpose === 7) input.setAttribute('enterkeyhint', 'search');
      else input.removeAttribute('enterkeyhint');
    }
    // Text input moves the focus between the hidden input and the mirror while the window has it.
    const focused = document.activeElement;
    const hidden = focused === w.input || focused === w.password;
    if (!hidden && !(w.a11yRoot && w.a11yRoot.contains(focused))) return;
    if (hidden && was.active && !active) focused.blur();
    FujuDomWeb.focusInput(w);
  }),

  fuju_domweb_post_wake__deps: ['$FujuDomWeb'],
  fuju_domweb_post_wake: () => FujuDomWeb.channel.port2.postMessage(0),

  fuju_domweb_clipboard_write__deps: ['$FujuDomWeb'],
  fuju_domweb_clipboard_write: (request, text, length) => {
    const value = FujuDomWeb.text(text, length);
    if (navigator.clipboard && navigator.clipboard.writeText) {
      navigator.clipboard.writeText(value).then(() => FujuDomWeb.clipboardResult(request, 2, ''), () => FujuDomWeb.clipboardResult(request, 0, ''));
      return 0;
    }
    return FujuDomWeb.copyCommand(value, null);
  },

  fuju_domweb_clipboard_write_html__deps: ['$FujuDomWeb'],
  fuju_domweb_clipboard_write_html: (request, text, length, html, htmlLength) => {
    const value = FujuDomWeb.text(text, length);
    const markup = FujuDomWeb.text(html, htmlLength);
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

  fuju_domweb_clipboard_read__deps: ['$FujuDomWeb'],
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

  fuju_domweb_open_uri__deps: ['$FujuDomWeb'],
  fuju_domweb_open_uri: (uri, length) => {
    const url = FujuDomWeb.text(uri, length);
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

  fuju_domweb_report_exit__deps: ['$FujuDomWeb'],
  fuju_domweb_report_exit: (kind, code, message, messageLength) => {
    const host = FujuDomWeb.hostElement();
    host.removeAttribute('data-fuju-loading');
    const detail = { code, message: FujuDomWeb.text(message, messageLength) };
    host.setAttribute(kind === 0 ? 'data-fuju-exited' : 'data-fuju-failed', '');
    host.dispatchEvent(new CustomEvent(kind === 0 ? 'fuju:exit' : 'fuju:error', { bubbles: true, detail }));
  },

  fuju_domweb_appearance__deps: ['$FujuDomWeb'],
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

  fuju_domweb_observe_appearance__deps: ['$FujuDomWeb'],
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

  fuju_domweb_fetch_bytes__deps: ['$FujuDomWeb'],
  fuju_domweb_fetch_bytes: (request, urlPtr, urlLength) => {
    const url = FujuDomWeb.text(urlPtr, urlLength);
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

  fuju_domweb_font_register__deps: ['$FujuDomWeb'],
  fuju_domweb_font_register: (request, familyPtr, familyLen, dataPtr, dataLen, isVariable, minWeight, maxWeight, weight, italic) => {
    const family = FujuDomWeb.text(familyPtr, familyLen);
    const bytes = HEAPU8.slice(dataPtr, dataPtr + dataLen);
    const descriptors = {
      weight: isVariable ? (Math.round(minWeight) + ' ' + Math.round(maxWeight)) : String(weight),
      style: italic ? 'italic' : 'normal',
    };
    const done = (status) => FujuDomWeb.deliver(() => FujuDomWeb.call(FujuDomWeb.FONT, request, status));
    if (typeof FontFace !== 'function' || !document.fonts) {
      done(-1);
      return;
    }
    try {
      const face = new FontFace(family, bytes, descriptors);
      face.load().then(
        (loaded) => {
          document.fonts.add(loaded);
          FujuDomWeb.fontsChanged();
          done(0);
        },
        () => done(-1));
    } catch (_) {
      done(-1);
    }
  },

  fuju_domweb_image_info__deps: ['$FujuDomWeb'],
  fuju_domweb_image_info: (request, dataPtr, length) => {
    const copy = HEAPU8.slice(dataPtr, dataPtr + length);
    FujuDomWeb.decodeImage(request, copy, false, 0, 0).catch((e) => FujuDomWeb.imageError(request, e && e.message ? e.message : e));
  },

  fuju_domweb_image_decode__deps: ['$FujuDomWeb'],
  fuju_domweb_image_decode: (request, dataPtr, length, desiredWidth, desiredHeight) => {
    const copy = HEAPU8.slice(dataPtr, dataPtr + length);
    FujuDomWeb.decodeImage(request, copy, true, desiredWidth, desiredHeight).catch((e) => FujuDomWeb.imageError(request, e && e.message ? e.message : e));
  },

  fuju_domweb_text_measure__deps: ['$FujuDomWeb'],
  fuju_domweb_text_measure: (text, length, family, familyLength, language, languageLength, weight, italic, rtl, size, out) => {
    const ctx = FujuDomWeb.textContext(FujuDomWeb.text(family, familyLength), FujuDomWeb.text(language, languageLength), weight, italic, rtl, size);
    const m = ctx.measureText(FujuDomWeb.text(text, length));
    const ascent = m.fontBoundingBoxAscent, descent = m.fontBoundingBoxDescent;
    HEAPF64.set([m.width, ascent >= 0 ? ascent : size * 0.8, descent >= 0 ? descent : size * 0.2,
      m.actualBoundingBoxLeft, m.actualBoundingBoxRight, m.actualBoundingBoxAscent, m.actualBoundingBoxDescent], out >> 3);
  },

  fuju_domweb_text_draw__deps: ['$FujuDomWeb'],
  fuju_domweb_text_draw: (text, length, family, familyLength, language, languageLength, weight, italic, rtl, size, x, y, width, height, pixels) => {
    const ctx = FujuDomWeb.textContext(FujuDomWeb.text(family, familyLength), FujuDomWeb.text(language, languageLength), weight, italic, rtl, size);
    const canvas = ctx.canvas;
    if (canvas.width < width || canvas.height < height) {
      canvas.width = Math.max(canvas.width, width);
      canvas.height = Math.max(canvas.height, height);
      FujuDomWeb.textFont = null;
      FujuDomWeb.textContext(FujuDomWeb.text(family, familyLength), FujuDomWeb.text(language, languageLength), weight, italic, rtl, size);
    }
    ctx.clearRect(0, 0, width, height);
    ctx.fillText(FujuDomWeb.text(text, length), x, y);
    HEAPU8.set(ctx.getImageData(0, 0, width, height).data, pixels);
  },

  fuju_domweb_file_features__deps: ['$FujuDomWeb'],
  fuju_domweb_file_features: () =>
    (typeof globalThis.showOpenFilePicker === 'function' ? 1 : 0) |
    (typeof globalThis.showSaveFilePicker === 'function' ? 2 : 0) |
    (typeof globalThis.showDirectoryPicker === 'function' ? 4 : 0),

  fuju_domweb_file_pick__deps: ['$FujuDomWeb'],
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
        const o = JSON.parse(FujuDomWeb.text(options, optionsLength));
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
    const types = FujuDomWeb.text(accept, acceptLength);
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

  fuju_domweb_file_cancel__deps: ['$FujuDomWeb'],
  fuju_domweb_file_cancel: (request) => {
    FujuDomWeb.fileRequests.delete(request);
  },

  fuju_domweb_file_release__deps: ['$FujuDomWeb'],
  fuju_domweb_file_release: (id) => {
    const value = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    if (value && value.stream) value.chain.then(() => value.stream.close()).catch(() => value.stream.abort().catch(() => {}));
  },

  fuju_domweb_file_read__deps: ['$FujuDomWeb'],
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

  fuju_domweb_file_take__deps: ['$FujuDomWeb'],
  fuju_domweb_file_take: (id, destination, length) => {
    const bytes = FujuDomWeb.files.get(id);
    FujuDomWeb.files.delete(id);
    if (bytes instanceof Uint8Array) HEAPU8.set(bytes.subarray(0, length), destination);
  },

  fuju_domweb_file_write_open__deps: ['$FujuDomWeb'],
  fuju_domweb_file_write_open: (request, id) => FujuDomWeb.fileTask(request, async () => {
    const handle = FujuDomWeb.fileHandle(id, 'file');
    await FujuDomWeb.permit(handle, 'readwrite');
    const stream = await handle.createWritable();
    FujuDomWeb.fileResult(request, 0, () => ({ handle: FujuDomWeb.keepFile({ stream, chain: Promise.resolve() }) }),
      () => stream.abort().catch(() => {}));
  }),

  fuju_domweb_writable_write__deps: ['$FujuDomWeb'],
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

  fuju_domweb_writable_flush__deps: ['$FujuDomWeb'],
  fuju_domweb_writable_flush: (request, id) => {
    const w = FujuDomWeb.files.get(id);
    FujuDomWeb.fileSettle(request, w && w.stream ? w.chain : Promise.resolve());
  },

  fuju_domweb_writable_close__deps: ['$FujuDomWeb'],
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

  fuju_domweb_folder_list__deps: ['$FujuDomWeb'],
  fuju_domweb_folder_list: (request, id) => FujuDomWeb.fileTask(request, async () => {
    const folder = FujuDomWeb.fileHandle(id, 'directory');
    await FujuDomWeb.permit(folder, 'read');
    const entries = [];
    for await (const entry of folder.values()) entries.push(entry);
    FujuDomWeb.fileItems(request, entries);
  }),

  fuju_domweb_folder_create_file__deps: ['$FujuDomWeb'],
  fuju_domweb_folder_create_file: (request, id, name, nameLength) => FujuDomWeb.fileTask(request, async () => {
    const folder = FujuDomWeb.fileHandle(id, 'directory');
    const fileName = FujuDomWeb.text(name, nameLength);
    await FujuDomWeb.permit(folder, 'readwrite');
    FujuDomWeb.fileItems(request, [await folder.getFileHandle(fileName, { create: true })]);
  }),

  fuju_domweb_file_remember__deps: ['$FujuDomWeb'],
  fuju_domweb_file_remember: (id, key, keyLength, database, databaseLength) => {
    const handle = FujuDomWeb.files.get(id);
    if (!handle || !handle.kind || !globalThis.indexedDB) return 0;
    const k = FujuDomWeb.text(key, keyLength);
    FujuDomWeb.openFileDatabase(FujuDomWeb.text(database, databaseLength))
      .then((db) => FujuDomWeb.fileStore(db, 'readwrite', (store) => store.put(handle, k)))
      .catch((e) => console.warn('A file could not be remembered: ' + ((e && e.message) || e)));
    return 1;
  },

  fuju_domweb_file_restore__deps: ['$FujuDomWeb'],
  fuju_domweb_file_restore: (request, key, keyLength, database, databaseLength) => {
    FujuDomWeb.fileRequests.add(request);
    const k = FujuDomWeb.text(key, keyLength);
    const name = FujuDomWeb.text(database, databaseLength);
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

  fuju_domweb_file_download__deps: ['$FujuDomWeb'],
  fuju_domweb_file_download: (name, nameLength, data, length) => FujuDomWeb.guard(() => {
    const url = URL.createObjectURL(new Blob([HEAPU8.slice(data, data + length)], { type: 'application/octet-stream' }));
    const link = document.createElement('a');
    link.href = url;
    link.download = FujuDomWeb.text(name, nameLength);
    link.style.display = 'none';
    document.body.appendChild(link);
    link.click();
    link.remove();
    setTimeout(() => URL.revokeObjectURL(url), 60000);
  }),

  fuju_domweb_log__deps: ['$FujuDomWeb'],
  fuju_domweb_log: (level, text, length) => {
    const message = FujuDomWeb.text(text, length);
    if (level >= 2) console.error(message);
    else if (level === 1) console.warn(message);
    else console.log(message);
  },
});
