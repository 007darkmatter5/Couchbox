// Polls the keyboard and one Xbox-style gamepad. Button numbers match
// GamepadMap in the launcher: A=0, B=1, d-pad=12..15, left stick=axes 0 and 1.
// The stick dead-zone matches GamepadMap.StickDeadzone (0.5).
window.couchboxInput = {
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
    ]);

    state.onKey = (event) => {
      if (!keys.has(event.key)) {
        return;
      }
      event.preventDefault();
      event.stopPropagation();
      state.dotNet.invokeMethodAsync("OnKey", event.key, event.repeat);
    };

    state.poll = () => {
      const pads = navigator.getGamepads ? navigator.getGamepads() : [];
      for (const pad of pads) {
        if (!pad) {
          continue;
        }
        for (let i = 0; i < pad.buttons.length; i++) {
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
