// Pure view update so tests can reach the done state without a browser.
function couchboxReduceUpdate(view, body, now) {
  const next = {
    state: view.state || "idle",
    message: view.message || "",
    log: view.log || "",
    target: view.target || "",
    showApply: !!view.showApply,
    showReboot: !!view.showReboot,
    showCheck: view.showCheck !== false,
    lastUpdated: now,
    warning: "",
    stopPolling: false,
    focusReboot: false,
  };
  if (!body) {
    next.warning = "Could not refresh the status.";
    return next;
  }
  next.state = body.state || next.state;
  next.target = body.target || next.target;
  if (body.log) next.log = body.log;
  if (next.state === "running") {
    next.showApply = false;
    next.showReboot = false;
    next.message = body.message || next.message || "Installing the update.";
    return next;
  }
  if (next.state === "done") {
    const version = next.target || "the update";
    next.showApply = false;
    next.showReboot = true;
    next.message = "Installed " + version + ". Reboot to start it.";
    next.stopPolling = true;
    next.focusReboot = true;
    return next;
  }
  if (next.state === "error") {
    next.showApply = true;
    next.showReboot = false;
    next.message = body.message || "The update did not install.";
    next.stopPolling = true;
    return next;
  }
  if (body.message) next.message = body.message;
  return next;
}

(function () {
  if (typeof document === "undefined") return;

  const versionEl = document.getElementById("current-version");
  const statusEl = document.getElementById("update-status");
  const updatedEl = document.getElementById("update-updated");
  const logEl = document.getElementById("update-log");
  const checkBtn = document.getElementById("check-update");
  const applyBtn = document.getElementById("apply-update");
  const rebootBtn = document.getElementById("reboot");
  let poll = 0;
  let polls = 0;
  let view = { state: "idle", message: statusEl.textContent, showCheck: true, showApply: false, showReboot: false };

  function paint(next) {
    view = next;
    statusEl.textContent = next.message || "";
    if (updatedEl) {
      const when = new Date(next.lastUpdated);
      const stamp = when.toLocaleTimeString([], { hour: "2-digit", minute: "2-digit", second: "2-digit" });
      updatedEl.textContent = next.warning
        ? "Last updated " + stamp + ". " + next.warning
        : "Last updated " + stamp + ".";
    }
    if (next.log) {
      logEl.hidden = false;
      logEl.textContent = next.log;
      logEl.scrollTop = logEl.scrollHeight;
    }
    applyBtn.hidden = !next.showApply;
    rebootBtn.hidden = !next.showReboot;
    rebootBtn.classList.toggle("reboot-ready", next.state === "done");
    if (next.focusReboot) rebootBtn.focus();
  }

  function show(body) {
    paint(couchboxReduceUpdate(view, body, Date.now()));
    if (view.stopPolling) window.clearInterval(poll);
  }

  async function refreshVersion() {
    const response = await fetch("/api/system");
    const body = await response.json();
    versionEl.textContent = body.version || "unknown";
  }

  async function refreshStatus() {
    const response = await fetch("/api/system/update");
    const body = await response.json();
    show(body);
    return body;
  }

  checkBtn.addEventListener("click", async () => {
    statusEl.textContent = "Checking for a newer release.";
    checkBtn.disabled = true;
    try {
      const response = await fetch("/api/system/update/check");
      const body = await response.json();
      if (body.available) {
        view.showApply = true;
        applyBtn.textContent = "Update now to " + body.available;
      } else {
        view.showApply = false;
      }
      show(body);
    } catch (error) {
      statusEl.textContent = "The update check did not finish. Try again.";
    } finally {
      checkBtn.disabled = false;
    }
  });

  function pollOnce() {
    polls += 1;
    refreshStatus().then((body) => {
      if (body && body.state === "idle" && polls > 5 && view.state !== "done") {
        statusEl.textContent = "The updater did not start.";
        applyBtn.hidden = false;
        window.clearInterval(poll);
      }
    }).catch(() => {
      paint(couchboxReduceUpdate(view, null, Date.now()));
    });
  }

  applyBtn.addEventListener("click", async () => {
    view = couchboxReduceUpdate(view, {
      state: "running",
      message: "Installing the update. This can take several minutes.",
    }, Date.now());
    paint(view);
    polls = 0;
    try {
      await fetch("/api/system/update", { method: "POST" });
    } catch (error) {
      statusEl.textContent = "The updater did not start. " + error;
      applyBtn.hidden = false;
      return;
    }
    window.clearInterval(poll);
    poll = window.setInterval(pollOnce, 2000);
    pollOnce();
  });

  rebootBtn.addEventListener("click", async () => {
    rebootBtn.disabled = true;
    statusEl.textContent = "Rebooting.";
    try {
      await fetch("/api/system/reboot", { method: "POST" });
    } catch (error) {
      statusEl.textContent = "Reboot did not start. " + error;
      rebootBtn.disabled = false;
    }
  });

  const launcherStatus = document.getElementById("launcher-status");
  const launcherBlazor = document.getElementById("launcher-blazor");
  const launcherClassic = document.getElementById("launcher-classic");

  async function chooseLauncher(mode) {
    const response = await fetch("/api/settings/launcher", {
      method: "POST",
      headers: { "Content-Type": "application/json" },
      body: JSON.stringify({ launcher: mode }),
    });
    const body = await response.json();
    if (launcherStatus) {
      launcherStatus.textContent = body.launcher === "classic"
        ? "Classic tiles will open after you go home."
        : "The new launcher will open after you go home.";
    }
    if (body.launcher === "blazor") location.assign("/");
  }

  if (launcherBlazor) {
    launcherBlazor.addEventListener("click", () => {
      chooseLauncher("blazor").catch((error) => {
        if (launcherStatus) launcherStatus.textContent = "The choice was not saved. " + error;
      });
    });
  }
  if (launcherClassic) {
    launcherClassic.addEventListener("click", () => {
      chooseLauncher("classic").catch((error) => {
        if (launcherStatus) launcherStatus.textContent = "The choice was not saved. " + error;
      });
    });
    fetch("/api/settings/launcher")
      .then((response) => response.json())
      .then((body) => {
        if (!launcherStatus || !body.launcher) return;
        launcherStatus.textContent = body.launcher === "classic"
          ? "Classic tiles open on this box. The new launcher is one choice away."
          : "The new launcher opens on this box. Classic tiles are one choice away.";
      })
      .catch(() => {});
  }

  refreshVersion().catch(() => {
    versionEl.textContent = "unknown";
  });
  refreshStatus().catch(() => {
    paint(couchboxReduceUpdate(view, null, Date.now()));
  });
})();
