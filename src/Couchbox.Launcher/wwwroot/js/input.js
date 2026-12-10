// Polls the keyboard and one Xbox-style gamepad. Button numbers match
// GamepadMap and PadTable in the launcher: d-pad=12..15 and left stick=axes 0 and 1
// only move; the other buttons are looked up per controller (see padButtonUsable).
// The stick dead-zone matches GamepadMap.StickDeadzone (0.5).
window.couchboxInput = {
  // Mouse: how long the drawn pointer stays after the last movement, and how far the mouse must move to show it.
  POINTER_IDLE_MS: 3000,
  POINTER_MIN_MOVE: 2,
  // DOM button number -> name used in the saved map (same words as ControlsStore).
  mouseButtonName(button) {
    return ["left", "middle", "right", "back", "forward"][button] || null;
  },
  // Defaults match ControlsMap.DefaultMouse; .NET pushes the saved ones with setMaps.
  maps: { mouse: { left: "select", right: "back", middle: "home", back: "back", forward: "nothing" } },
  setMaps(maps) {
    if (maps && maps.mouse) {
      this.maps = { ...this.maps, mouse: { ...maps.mouse } };
    }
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
  // Retro Games > Controls: the ids of the controllers with the "standard" mapping that the browser sees (only those send every button;
  // see padButtonUsable). The launcher matches them to the controller picked on the page by their vendor and product ids.
  padIds() {
    const pads = navigator.getGamepads ? navigator.getGamepads() : [];
    const ids = [];
    for (const pad of pads) {
      if (pad && pad.connected && pad.mapping === "standard") {
        ids.push(pad.id || "");
      }
    }
    return ids;
  },
  start(dotNet) {
    const state = { dotNet, raf: 0, buttons: new Map(), stick: "" };
    const keys = new Set([
      "ArrowUp",
      "ArrowDown",
      "ArrowLeft",
      "ArrowRight",
      "Enter",
      "NumpadEnter",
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
      // Some remote keys arrive with an unhelpful key but a named code.
      let key = event.key;
      if (!keys.has(key) && !swallowed.has(key) && (keys.has(event.code) || swallowed.has(event.code))) {
        key = event.code;
      }
      if (swallowed.has(key)) {
        event.preventDefault();
        event.stopPropagation();
        // Still counts as activity (idle timer); the launcher does nothing with it.
        state.dotNet.invokeMethodAsync("OnKey", key, event.repeat);
        return;
      }
      if (!keys.has(key)) {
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
      state.dotNet.invokeMethodAsync("OnKey", key, event.repeat);
    };

    // Which buttons we may forward. The launcher turns the page index into a logical
    // button with a per-controller table (PadTable.cs) keyed by the Vendor/Product in
    // pad.id, which is sent along. Pads with the "standard" mapping use the W3C
    // numbers (A 0, B 1, X 2, Y 3, LB 4, RB 5, Back/View 8, Start 9, Guide 16). On a
    // raw (non-standard) pad the numbers mean something else and are not guessed, so
    // only A, B and the d-pad (0, 1, 12-15) are used there.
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
      for (const pad of pads) {
        if (!pad) {
          continue;
        }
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
    window.addEventListener("keydown", state.onAnyKey, true);
    window.addEventListener("keydown", state.onKey, true);
    window.addEventListener("mousemove", state.onMove, true);
    mouseEvents.forEach((name) => window.addEventListener(name, state.onMouseButton, true));
    window.addEventListener("wheel", state.onWheel, { capture: true, passive: false });
    window.addEventListener("dragstart", state.stopEvent, true);
    window.addEventListener("selectstart", state.stopEvent, true);
    state.raf = requestAnimationFrame(state.poll);
    return {
      stop() {
        window.removeEventListener("keydown", state.onAnyKey, true);
        window.removeEventListener("keydown", state.onKey, true);
        window.removeEventListener("mousemove", state.onMove, true);
        mouseEvents.forEach((name) => window.removeEventListener(name, state.onMouseButton, true));
        window.removeEventListener("wheel", state.onWheel, true);
        window.removeEventListener("dragstart", state.stopEvent, true);
        window.removeEventListener("selectstart", state.stopEvent, true);
        clearTimeout(hideTimer);
        cancelAnimationFrame(state.raf);
      },
    };
  },
};
