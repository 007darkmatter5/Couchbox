// Keyboard, mouse, and the Gamepad API all become the same navigation actions.
// couchbox-input owns the global Home key while another app is in front.
// TODO(M3): this module is the stand-in for the Blazor spatial-navigation script.
(function () {
  const REPEAT_DELAY = 350;
  const REPEAT_EVERY = 140;
  let pointer = false;
  let hideTimer = 0;

  function hideCursorSoon() {
    document.documentElement.classList.add("cursor-hidden");
  }

  function onMouseMove() {
    pointer = true;
    document.documentElement.classList.remove("cursor-hidden");
    clearTimeout(hideTimer);
    hideTimer = setTimeout(hideCursorSoon, 3000);
  }

  function focusables() {
    const dialog = document.querySelector(".dialog:not([hidden])");
    const root = dialog || document;
    return [...root.querySelectorAll("button, a")].filter((el) => !el.disabled && el.offsetParent !== null && !el.classList.contains("home-button"));
  }

  function move(direction) {
    const items = focusables();
    if (items.length === 0) return;
    const current = items.includes(document.activeElement) ? document.activeElement : items[0];
    const rect = current.getBoundingClientRect();
    const cx = rect.left + rect.width / 2;
    const cy = rect.top + rect.height / 2;
    let best = null;
    let bestScore = Infinity;
    for (const el of items) {
      if (el === current) continue;
      const r = el.getBoundingClientRect();
      const dx = r.left + r.width / 2 - cx;
      const dy = r.top + r.height / 2 - cy;
      if (direction === "Left" && dx >= -8) continue;
      if (direction === "Right" && dx <= 8) continue;
      if (direction === "Up" && dy >= -8) continue;
      if (direction === "Down" && dy <= 8) continue;
      const primary = direction === "Left" || direction === "Right" ? Math.abs(dx) : Math.abs(dy);
      const secondary = direction === "Left" || direction === "Right" ? Math.abs(dy) : Math.abs(dx);
      const score = primary + secondary * 4;
      if (score < bestScore) {
        bestScore = score;
        best = el;
      }
    }
    (best || current).focus();
  }

  function activate() {
    const el = document.activeElement;
    if (el && typeof el.click === "function") el.click();
  }

  window.CouchboxInput = {
    attach(handlers) {
      hideCursorSoon();
      document.addEventListener("mousemove", onMouseMove);
      document.addEventListener("pointerover", (event) => {
        if (!pointer) return;
        const tile = event.target.closest("button, a");
        if (tile) tile.focus();
      });
      document.addEventListener("contextmenu", (event) => {
        event.preventDefault();
        handlers.onAction("Back");
      });
      document.addEventListener("keydown", (event) => {
        const map = {
          ArrowUp: "Up",
          ArrowDown: "Down",
          ArrowLeft: "Left",
          ArrowRight: "Right",
          Enter: "Select",
          NumpadEnter: "Select",
          " ": "Select",
          Escape: "Back",
          Backspace: "Back",
          F12: "Home",
          m: "Menu",
          M: "Menu",
        };
        const action = map[event.key];
        if (!action) return;
        if (action === "Up" || action === "Down" || action === "Left" || action === "Right") {
          event.preventDefault();
          move(action);
          return;
        }
        if (action === "Select") return;
        event.preventDefault();
        handlers.onAction(action);
      });

      const held = new Map();
      function press(action) {
        if (action === "Up" || action === "Down" || action === "Left" || action === "Right") move(action);
        else if (action === "Select") activate();
        else handlers.onAction(action);
      }
      function poll() {
        const pads = navigator.getGamepads ? navigator.getGamepads() : [];
        const now = performance.now();
        for (const pad of pads) {
          if (!pad) continue;
          const buttons = [
            [12, "Up"], [13, "Down"], [14, "Left"], [15, "Right"],
            [0, "Select"], [1, "Back"], [16, "Home"], [2, "Menu"], [3, "Menu"], [9, "Menu"],
          ];
          const down = new Set();
          for (const [index, action] of buttons) {
            if (pad.buttons[index] && pad.buttons[index].pressed) down.add(action);
          }
          const ax = pad.axes[0] || 0;
          const ay = pad.axes[1] || 0;
          if (ax < -0.45) down.add("Left");
          if (ax > 0.45) down.add("Right");
          if (ay < -0.45) down.add("Up");
          if (ay > 0.45) down.add("Down");
          if (pad.buttons[1] && pad.buttons[1].pressed && pad.buttons[9] && pad.buttons[9].pressed) {
            const since = held.get("chord") || now;
            held.set("chord", since);
            if (now - since > 2000 && !held.get("chord-sent")) {
              held.set("chord-sent", true);
              handlers.onAction("Home");
            }
          } else {
            held.delete("chord");
            held.delete("chord-sent");
          }
          for (const action of ["Up", "Down", "Left", "Right", "Select", "Back", "Home", "Menu"]) {
            const key = pad.index + ":" + action;
            if (down.has(action)) {
              const state = held.get(key);
              if (!state) {
                held.set(key, { at: now, next: now + REPEAT_DELAY });
                if (action !== "Home" || !held.get("chord")) press(action);
              } else if (now >= state.next && (action === "Up" || action === "Down" || action === "Left" || action === "Right")) {
                state.next = now + REPEAT_EVERY;
                press(action);
              }
            } else {
              held.delete(key);
            }
          }
        }
        requestAnimationFrame(poll);
      }
      requestAnimationFrame(poll);
      const first = focusables()[0];
      if (first) first.focus();
    },
  };

  function installHomeButton() {
    // The Blazor shell draws its own Home button, and only off the tile row.
    if (!document.body || document.body.dataset.launcher === "blazor" || document.querySelector(".home-button")) return;
    const button = document.createElement("button");
    button.type = "button";
    button.className = "home-button";
    button.textContent = "Home";
    button.addEventListener("click", () => {
      fetch("/api/home", { method: "POST" }).finally(() => {
        if (location.pathname !== "/") location.assign("/");
      });
    });
    document.body.appendChild(button);
  }

  if (document.body) installHomeButton();
  else document.addEventListener("DOMContentLoaded", installHomeButton);
})();
