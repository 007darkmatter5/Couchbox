// Polls the keyboard and one Xbox-style gamepad. Button numbers match
// GamepadMap in the launcher: A=0, B=1, Start=9 (Settings), Guide=16 (Home),
// d-pad=12..15, left stick=axes 0 and 1.
// The stick dead-zone matches GamepadMap.StickDeadzone (0.5).
window.couchboxInput = {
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

    // Which buttons we may forward. Start (9) and Guide (16) exist only in the
    // "standard" mapping; on a raw pad the numbers mean something else, so only
    // A, B and the d-pad (0, 1, 12-15) are used there.
    // 8BitDo Pro 2 in X mode over Bluetooth (045e:02e0) has no BTN_START; Chromium
    // fills standard 9 from the right bumper, so 9 is dropped for it (otherwise
    // every RB press would open Settings). Its Guide (KEY_MENU) is standard 16.
    const padButtonUsable = (pad, i) => {
      if (i !== 9 && i !== 16) {
        return true;
      }
      if (pad.mapping !== "standard") {
        return false;
      }
      if (i === 9 && /Vendor: 045e Product: 02e0/i.test(pad.id || "")) {
        if (!state.warned045e) {
          state.warned045e = true;
          console.log("couchbox: 045e:02e0 Start not mapped");
        }
        return false;
      }
      return true;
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
            state.dotNet.invokeMethodAsync("OnPadButton", i);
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

    window.addEventListener("keydown", state.onKey, true);
    state.raf = requestAnimationFrame(state.poll);
    return {
      stop() {
        window.removeEventListener("keydown", state.onKey, true);
        cancelAnimationFrame(state.raf);
      },
    };
  },
};
