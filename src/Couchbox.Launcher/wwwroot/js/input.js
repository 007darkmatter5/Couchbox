// Polls the keyboard and one Xbox-style gamepad. Button numbers match
// GamepadMap and PadTable in the launcher: d-pad=12..15 and left stick=axes 0 and 1
// only move; the other buttons are looked up per controller (see padButtonUsable).
// A few known pads that Chromium gives no "standard" mapping are translated to the standard
// layout first (KNOWN_NONSTANDARD, standardView), so everything below only sees standard numbers.
// The stick dead-zone matches GamepadMap.StickDeadzone (0.5).
window.couchboxInput = {
  // Mouse: how long the drawn pointer stays after the last movement, and how far the mouse must move to show it.
  POINTER_IDLE_MS: 3000,
  POINTER_MIN_MOVE: 2,
  // How long Select must be held on a Home tile before reorder mode starts (ms).
  HOLD_MS: 600,
  // DOM button number -> name used in the saved map (same words as ControlsStore).
  mouseButtonName(button) {
    return ["left", "middle", "right", "back", "forward"][button] || null;
  },
  // Defaults match ControlsMap.DefaultMouse; .NET pushes the saved ones with setMaps.
  maps: { mouse: { left: "select", right: "back", middle: "home", back: "back", forward: "nothing" } },
  // Remote keys the saved remote map knows (the defaults until .NET pushes them), and whether the Remote buttons
  // page is open: then every remote button is sent so the page can name it.
  remoteKeys: new Set(),
  learning: false,
  setMaps(maps) {
    if (maps && maps.mouse) {
      this.maps = { ...this.maps, mouse: { ...maps.mouse } };
    }
    if (maps && Array.isArray(maps.remote)) {
      this.remoteKeys = new Set(maps.remote);
    }
  },
  setLearning(on) {
    this.learning = !!on;
  },
  // The name for a key event: its key, or when that is empty or "Unidentified" its code ("code:..."), or its key
  // code ("keycode:178"), or "Unidentified" when it has none of them (the launcher shows that as not supported).
  keyId(event) {
    const key = event.key;
    if (key && key !== "Unidentified") {
      return key;
    }
    if (event.code && event.code !== "Unidentified") {
      return "code:" + event.code;
    }
    if (event.keyCode && event.keyCode !== 229) {
      return "keycode:" + event.keyCode;
    }
    return "Unidentified";
  },
  // Modifier and lock keys are never remote buttons.
  isModifier(key) {
    return ["Shift", "Control", "Alt", "Meta", "AltGraph", "CapsLock", "NumLock", "ScrollLock", "Fn", "FnLock", "OS", "Hyper", "Super", "Dead", "Process"].includes(key);
  },
  // The action word for a DOM button: select, back, home, settings or nothing.
  mouseAction(button) {
    const name = this.mouseButtonName(button);
    return (name && this.maps.mouse[name]) || "nothing";
  },
  moved(dx, dy) {
    return Math.hypot(dx, dy) >= this.POINTER_MIN_MOVE;
  },
  // Wheel delta in pixels for a box that is `page` pixels tall (deltaMode 0 pixels, 1 lines, 2 pages).
  wheelPixels(delta, mode, page) {
    return mode === 1 ? delta * 40 : mode === 2 ? delta * page : delta;
  },
  // The nearest ancestor of el that can scroll up/down (a known scroll box or any overflow auto/scroll box).
  scrollParent(el) {
    for (; el && el.nodeType === 1; el = el.parentElement) {
      if (el.scrollHeight <= el.clientHeight) {
        continue;
      }
      if (el.matches(".net-scroll, .bt-found-list, .report-scroll, .update-notes")) {
        return el;
      }
      const overflow = getComputedStyle(el).overflowY;
      if (overflow === "auto" || overflow === "scroll") {
        return el;
      }
    }
    return null;
  },
  // Scroll the highlighted button (or key) into view on long pages.
  reveal() {
    const el = document.querySelector(".net-scroll .focused, .osk .focused");
    if (el && el.scrollIntoView) {
      el.scrollIntoView({ block: "nearest" });
    }
  },
  // Status page: scroll the report. A "line" is a comfortable chunk (about a
  // third of the visible area), a "page" is nearly the whole area.
  scrollReport(direction, page) {
    const el = document.querySelector(".report-scroll");
    if (!el) {
      return;
    }
    const step = Math.max(40, el.clientHeight * (page ? 0.9 : 0.35));
    el.scrollBy({ top: direction * step, behavior: "smooth" });
  },
  // Settings > Updates "What's new" panel: scroll it a chunk (direction -1, 1; 0 only measures) and say
  // whether where it is heading is the top / the bottom. A target still on its way is remembered so quick
  // repeated presses add up instead of all starting from the same place.
  scrollNotes(direction) {
    const el = document.querySelector(".update-notes");
    if (!el) {
      return { atTop: true, atBottom: true };
    }
    const max = Math.max(0, el.scrollHeight - el.clientHeight);
    const now = Date.now();
    const from = el.cbxPending !== undefined && now - el.cbxPendingAt < 700 ? el.cbxPending : el.scrollTop;
    let target = from;
    if (direction !== 0) {
      target = Math.min(max, Math.max(0, from + direction * Math.max(40, el.clientHeight * 0.35)));
      el.cbxPending = target;
      el.cbxPendingAt = now;
      el.scrollTo({ top: target, behavior: "smooth" });
    }
    return { atTop: target <= 1, atBottom: target >= max - 1 };
  },
  // Pads that Chromium reports with mapping "" (raw joydev numbers) but whose raw layout is known. Key: "vvvv:pppp"
  // (lower-case hex, from pad.id). `buttons` has one source per W3C standard button 0..16 and `axes` one raw axis per
  // standard axis 0..3. A source is { button: n } (raw button), { axis: n, trigger: true } (a trigger axis resting at -1,
  // full press +1: pressed above 0, value (v+1)/2) or { axis: n, atMost: x } / { axis: n, atLeast: x } (d-pad on an axis).
  // To add a pad: add its entry here (and, for games, a built-in RetroArch profile in the launcher; see the README).
  KNOWN_NONSTANDARD: {
    // Microsoft "Xbox Wireless Controller" over Bluetooth LE (kernel hid-generic). Raw b2, b5, b8 and b9 never fire.
    "045e:0b4f": {
      buttons: [
        { button: 0 }, // 0 A
        { button: 1 }, // 1 B
        { button: 3 }, // 2 X
        { button: 4 }, // 3 Y
        { button: 6 }, // 4 LB
        { button: 7 }, // 5 RB
        { axis: 5, trigger: true }, // 6 LT
        { axis: 4, trigger: true }, // 7 RT
        { button: 10 }, // 8 View
        { button: 11 }, // 9 Menu
        { button: 13 }, // 10 left stick click
        { button: 14 }, // 11 right stick click
        { axis: 7, atMost: -0.5 }, // 12 d-pad up
        { axis: 7, atLeast: 0.5 }, // 13 d-pad down
        { axis: 6, atMost: -0.5 }, // 14 d-pad left
        { axis: 6, atLeast: 0.5 }, // 15 d-pad right
        { button: 12 }, // 16 Xbox / Guide
      ],
      axes: [0, 1, 2, 3],
    },
  },
  // "045e:0b4f" from "... (Vendor: 045e Product: 0b4f)" (Chromium) or "045e-0b4f-Name" (Firefox), else null.
  padKey(id) {
    const text = id || "";
    const m = /Vendor:\s*([0-9a-f]{4})\s+Product:\s*([0-9a-f]{4})/i.exec(text) || /^([0-9a-f]{4})-([0-9a-f]{4})-/i.exec(text);
    return m ? (m[1] + ":" + m[2]).toLowerCase() : null;
  },
  // A Gamepad-like object turned into the standard layout { id, index, mapping: "standard", buttons: [{ pressed, value }], axes },
  // or null when the pad is not in KNOWN_NONSTANDARD or already reports "standard" (never translated twice).
  standardView(pad) {
    if (!pad || pad.mapping === "standard") {
      return null;
    }
    const key = this.padKey(pad.id);
    const layout = key ? this.KNOWN_NONSTANDARD[key] : null;
    if (!layout) {
      return null;
    }
    const rawButtons = pad.buttons || [];
    const rawAxes = pad.axes || [];
    const buttons = layout.buttons.map((src) => {
      if (src.button !== undefined) {
        const b = rawButtons[src.button];
        return { pressed: !!(b && b.pressed), value: b ? b.value || (b.pressed ? 1 : 0) : 0 };
      }
      const v = rawAxes[src.axis];
      if (typeof v !== "number" || Number.isNaN(v)) {
        return { pressed: false, value: 0 };
      }
      if (src.trigger) {
        return { pressed: v > 0, value: Math.min(1, Math.max(0, (v + 1) / 2)) };
      }
      const on = src.atMost !== undefined ? v <= src.atMost : v >= src.atLeast;
      return { pressed: on, value: on ? 1 : 0 };
    });
    const axes = layout.axes.map((n) => (typeof rawAxes[n] === "number" ? rawAxes[n] : 0));
    return { id: pad.id, index: pad.index, mapping: "standard", connected: pad.connected, buttons, axes };
  },
  // Retro Games > Controls: the ids of the controllers with the "standard" mapping that the browser sees, real or translated
  // (only those send every button; see padButtonUsable). The id is the browser's own. The launcher matches them to the
  // controller picked on the page by their vendor and product ids.
  padIds() {
    const pads = navigator.getGamepads ? navigator.getGamepads() : [];
    const ids = [];
    for (const pad of pads) {
      if (pad && pad.connected && (pad.mapping === "standard" || this.standardView(pad))) {
        ids.push(pad.id || "");
      }
    }
    return ids;
  },
  start(dotNet) {
    const state = { dotNet, raf: 0, buttons: new Map(), stick: "" };
    // Arrows and OK: always sent, never remapped (KeyMap.FromFixedKey).
    const fixedKeys = new Set(["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Enter", "NumpadEnter"]);
    // Remote keys the launcher has always used (the default remote map, ControlsMap/RemoteKeys.Defaults); the saved map
    // adds the buttons that were learned (api.remoteKeys).
    const defaultKeys = new Set([
      "Escape",
      "BrowserBack",
      "GoBack",
      "BrowserHome",
      "GoHome",
      "ContextMenu",
      "PageUp",
      "PageDown",
      "ChannelUp",
      "ChannelDown",
    ]);
    // Space is OK on Home only (the Home tiles; hold it to reorder). Everywhere else it stays a typed space for the on-screen keyboard.
    const onHome = () => !!document.querySelector(".tiles");
    const known = (k) => fixedKeys.has(k) || defaultKeys.has(k) || window.couchboxInput.remoteKeys.has(k) || (k === " " && onHome());
    // Remote keys the launcher ignores and Chromium must not act on (search, forward, reload ...).
    // Must match KeyMap.IsSwallowed.
    const swallowed = new Set([
      "BrowserSearch",
      "BrowserForward",
      "BrowserRefresh",
      "BrowserStop",
      "BrowserFavorites",
      "GoForward",
    ]);

    state.onKey = (event) => {
      const api = window.couchboxInput;
      // Some remote keys arrive with an unhelpful key but a named code.
      let key = event.key;
      if (!known(key) && !swallowed.has(key) && (known(event.code) || swallowed.has(event.code))) {
        key = event.code;
      }
      if (!known(key) && !swallowed.has(key) && (!key || key === "Unidentified")) {
        // No DOM key: a code or key code if there is one (it can be learned), else "Unidentified" (not supported).
        key = api.keyId(event);
        if (!known(key) && !api.learning) {
          return;
        }
      }
      if (swallowed.has(key) && !known(key)) {
        event.preventDefault();
        event.stopPropagation();
        // Still counts as activity (idle timer); the launcher does nothing with it (unless the Remote buttons page is open).
        state.dotNet.invokeMethodAsync("OnKey", key, event.repeat);
        return;
      }
      if (!known(key)) {
        if (
          api.learning &&
          !event.ctrlKey &&
          !event.altKey &&
          !event.metaKey &&
          (key.length > 1 || key === "Unidentified") &&
          key !== "Backspace" &&
          !api.isModifier(key)
        ) {
          // The Remote buttons page is open: tell it which button this is.
          event.preventDefault();
          event.stopPropagation();
          state.dotNet.invokeMethodAsync("OnKey", key, event.repeat);
          return;
        }
        // Typing on a physical keyboard. The launcher only uses it while its
        // on-screen keyboard is open.
        if (
          !event.ctrlKey &&
          !event.altKey &&
          !event.metaKey &&
          (event.key.length === 1 || event.key === "Backspace")
        ) {
          event.preventDefault();
          event.stopPropagation();
          state.dotNet.invokeMethodAsync("OnText", event.key);
        }
        return;
      }
      event.preventDefault();
      event.stopPropagation();
      if (holdable(key)) {
        // Select on Home waits for the release (tap) or the timer (hold).
        if (!event.repeat) {
          state.startHold(key); // a fresh press always restarts it, even after a keyup that never came
        }
        return;
      }
      state.dotNet.invokeMethodAsync("OnKey", key, event.repeat);
    };

    // Hold Select on a Home tile (0.6.68): a tap opens the tile when the key is let go; a hold of HOLD_MS starts reorder mode and
    // the release then does nothing. Key repeat is swallowed while the press is pending, whether the key repeats or not (a
    // remote without repeat is covered by the timer from the first press). Reorder mode itself (the .reordering class)
    // sends Select at once, as it did before.
    const hold = { key: null, timer: 0, fired: false };
    const holdKeys = new Set(["Enter", "NumpadEnter", " "]);
    const holdable = (key) => holdKeys.has(key) && !!document.querySelector(".tiles:not(.reordering)");
    const clearHold = () => {
      clearTimeout(hold.timer);
      hold.key = null;
      hold.fired = false;
    };
    state.startHold = (key) => {
      clearHold();
      hold.key = key;
      hold.timer = setTimeout(() => {
        hold.fired = true;
        state.dotNet.invokeMethodAsync("OnHold");
      }, window.couchboxInput.HOLD_MS);
    };
    state.onKeyUp = (event) => {
      let key = event.key;
      if (!known(key) && known(event.code)) {
        key = event.code;
      }
      if (key === " " && hold.key === " ") {
        event.preventDefault(); // Space would otherwise click the focused tile itself on release
      }
      if (hold.key === null || hold.key !== key) {
        return;
      }
      const wasHeld = hold.fired;
      clearHold();
      if (!wasHeld) {
        state.dotNet.invokeMethodAsync("OnKey", key, false);
      }
    };

    // Which buttons we may forward. The launcher turns the page index into a logical
    // button with a per-controller table (PadTable.cs) keyed by the Vendor/Product in
    // pad.id, which is sent along. Pads with the "standard" mapping use the W3C
    // numbers (A 0, B 1, X 2, Y 3, LB 4, RB 5, Back/View 8, Start 9, Guide 16). On a
    // raw (non-standard) pad the numbers mean something else and are not guessed, so
    // only A, B and the d-pad (0, 1, 12-15) are used there, unless the pad is in
    // KNOWN_NONSTANDARD: the poll loop then reads its standardView, which has mapping "standard".
    // 8BitDo Pro 2 in X mode over Bluetooth (045e:02e0): the kernel gives raw 0..9 =
    // BTN 304..313 and raw 10 = KEY_MENU; physical Start is raw 7 = BTN_TR, which
    // Chromium reports as standard 9, and Guide is raw 10 = KEY_MENU = standard 16.
    // So its table is the standard one and nothing is dropped.
    const padButtonUsable = (pad, i) => {
      if (pad.mapping === "standard") {
        return true;
      }
      return i === 0 || i === 1 || (i >= 12 && i <= 15);
    };

    state.poll = () => {
      const pads = navigator.getGamepads ? navigator.getGamepads() : [];
      for (const raw of pads) {
        if (!raw) {
          continue;
        }
        const pad = window.couchboxInput.standardView(raw) || raw;
        for (let i = 0; i < pad.buttons.length; i++) {
          if (!padButtonUsable(pad, i)) {
            continue;
          }
          const down = !!pad.buttons[i].pressed;
          const id = pad.index + ":" + i;
          const was = state.buttons.get(id) || false;
          if (down && !was) {
            state.hidePointer();
            state.dotNet.invokeMethodAsync("OnPadButton", i, pad.id || "");
          }
          // Press and release, for the controller picture on Settings > Controls.
          if (down !== was) {
            state.dotNet.invokeMethodAsync("OnPadState", i, down, pad.id || "");
          }
          state.buttons.set(id, down);
        }
        const x = pad.axes[0] || 0;
        const y = pad.axes[1] || 0;
        let zone = "";
        if (x <= -0.5) zone = "left";
        else if (x >= 0.5) zone = "right";
        else if (y <= -0.5) zone = "up";
        else if (y >= 0.5) zone = "down";
        const stickId = pad.index + ":" + zone;
        if (zone && stickId !== state.stick) {
          state.dotNet.invokeMethodAsync("OnPadStick", x, y);
        }
        state.stick = pad.index + ":" + zone;
      }
      state.raf = requestAnimationFrame(state.poll);
    };

    // ---- Mouse: drawn pointer, buttons, wheel. The system pointer stays hidden (cursor: none in CSS). ----
    const api = window.couchboxInput;
    const pointer = document.getElementById("cbx-pointer");
    let shown = false;
    let hideTimer = 0;
    let lastX = 0;
    let lastY = 0;
    let synthetic = false; // true while we send our own click, so we do not handle it again
    let down = null; // { button, target } of the press that is in progress

    const hidePointer = () => {
      clearTimeout(hideTimer);
      shown = false;
      if (pointer) pointer.classList.remove("on");
    };
    const restartTimer = () => {
      clearTimeout(hideTimer);
      hideTimer = setTimeout(hidePointer, api.POINTER_IDLE_MS);
    };
    const place = (x, y) => {
      if (pointer) pointer.style.transform = "translate(" + x + "px," + y + "px)";
    };
    state.onMove = (event) => {
      if (!shown) {
        // Ignore a bumped desk or sensor jitter: need a real move from where it was last seen.
        if (!api.moved(event.clientX - lastX, event.clientY - lastY)) {
          return;
        }
        shown = true;
        if (pointer) pointer.classList.add("on");
      }
      lastX = event.clientX;
      lastY = event.clientY;
      place(lastX, lastY);
      restartTimer();
    };
    // Any key or pad button: the person is using the remote or pad, not the mouse.
    state.onAnyKey = () => hidePointer();
    state.hidePointer = hidePointer;

    const buttonUnder = (el) => (el && el.closest ? el.closest("button") : null);
    const swallow = (event) => {
      event.preventDefault();
      event.stopImmediatePropagation();
    };
    // pointerdown/up, mousedown/up, click, auxclick, contextmenu all come here (capture phase).
    state.onMouseButton = (event) => {
      if (event.type === "contextmenu") {
        event.preventDefault(); // never a right-click menu
      }
      if (synthetic) {
        return;
      }
      // A press keeps the pointer up and restarts the 3 s timer.
      if (shown && (event.type === "pointerdown" || event.type === "pointerup")) {
        restartTimer();
      }
      const button = event.type === "contextmenu" ? 2 : event.button;
      const action = api.mouseAction(button);
      if (button === 0 && action === "select") {
        return; // the native click reaches the existing @onclick handlers
      }
      // Everything else is stopped before it reaches a button (side buttons 3/4 would also
      // make Chromium go back/forward in its history).
      swallow(event);
      if (event.type === "pointerdown" && (!event.pointerType || event.pointerType === "mouse")) {
        down = { button, target: buttonUnder(event.target) };
        if (action === "back" || action === "home" || action === "settings") {
          state.dotNet.invokeMethodAsync("OnMouseAction", action);
        }
      } else if (event.type === "pointerup" && down && down.button === button) {
        // Select on a button other than the left one: click the button under the pointer,
        // if the press and the release are on the same one.
        const target = buttonUnder(event.target);
        if (action === "select" && target && target === down.target) {
          synthetic = true;
          try {
            target.click();
          } finally {
            synthetic = false;
          }
        }
        down = null;
      }
    };
    state.onWheel = (event) => {
      if (shown) restartTimer();
      const box = api.scrollParent(document.elementFromPoint(event.clientX, event.clientY));
      if (!box) {
        return;
      }
      event.preventDefault();
      box.scrollBy({ top: api.wheelPixels(event.deltaY, event.deltaMode, box.clientHeight) });
    };
    state.stopEvent = (event) => event.preventDefault();

    const mouseEvents = ["pointerdown", "pointerup", "mousedown", "mouseup", "click", "auxclick", "contextmenu"];
    // F12 is one of the keys that take a full-screen program (Steam, a game) away from the screen. While the launcher page itself is in front
    // (the "Opening ..." card behind a starting game) Chromium must not answer it with its blocked-DevTools notice.
    state.onF12 = (event) => {
      if (event.key === "F12") {
        event.preventDefault();
      }
    };
    window.addEventListener("keydown", state.onF12, true);
    window.addEventListener("keydown", state.onAnyKey, true);
    window.addEventListener("keydown", state.onKey, true);
    window.addEventListener("keyup", state.onKeyUp, true);
    window.addEventListener("mousemove", state.onMove, true);
    mouseEvents.forEach((name) => window.addEventListener(name, state.onMouseButton, true));
    window.addEventListener("wheel", state.onWheel, { capture: true, passive: false });
    window.addEventListener("dragstart", state.stopEvent, true);
    window.addEventListener("selectstart", state.stopEvent, true);
    state.raf = requestAnimationFrame(state.poll);
    return {
      stop() {
        window.removeEventListener("keydown", state.onF12, true);
        window.removeEventListener("keydown", state.onAnyKey, true);
        window.removeEventListener("keydown", state.onKey, true);
        window.removeEventListener("keyup", state.onKeyUp, true);
        window.removeEventListener("mousemove", state.onMove, true);
        mouseEvents.forEach((name) => window.removeEventListener(name, state.onMouseButton, true));
        window.removeEventListener("wheel", state.onWheel, true);
        window.removeEventListener("dragstart", state.stopEvent, true);
        window.removeEventListener("selectstart", state.stopEvent, true);
        clearTimeout(hideTimer);
        clearHold();
        cancelAnimationFrame(state.raf);
      },
    };
  },
};
