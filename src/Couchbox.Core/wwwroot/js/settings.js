(function () {
  const versionEl = document.getElementById("current-version");
  const statusEl = document.getElementById("update-status");
  const logEl = document.getElementById("update-log");
  const checkBtn = document.getElementById("check-update");
  const applyBtn = document.getElementById("apply-update");
  const rebootBtn = document.getElementById("reboot");
  let poll = 0;
  let polls = 0;

  function show(body) {
    if (!body) return;
    if (body.message) statusEl.textContent = body.message;
    if (body.log) {
      logEl.hidden = false;
      logEl.textContent = body.log;
    }
    if (body.state === "done") {
      applyBtn.hidden = true;
      rebootBtn.hidden = false;
      window.clearInterval(poll);
    } else if (body.state === "error") {
      applyBtn.disabled = false;
      window.clearInterval(poll);
    }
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
      show(body);
      if (body.available) {
        applyBtn.hidden = false;
        applyBtn.disabled = false;
        applyBtn.textContent = "Update now to " + body.available;
      } else {
        applyBtn.hidden = true;
      }
    } catch (error) {
      statusEl.textContent = "The check failed. " + error;
    } finally {
      checkBtn.disabled = false;
    }
  });

  applyBtn.addEventListener("click", async () => {
    applyBtn.disabled = true;
    statusEl.textContent = "Installing the update. This can take several minutes.";
    polls = 0;
    await fetch("/api/system/update", { method: "POST" });
    window.clearInterval(poll);
    poll = window.setInterval(async () => {
      polls += 1;
      const body = await refreshStatus();
      if (body.state === "idle" && polls > 5) {
        statusEl.textContent = "The updater did not start.";
        applyBtn.disabled = false;
        window.clearInterval(poll);
      }
    }, 2000);
  });

  rebootBtn.addEventListener("click", async () => {
    rebootBtn.disabled = true;
    statusEl.textContent = "Rebooting.";
    await fetch("/api/system/reboot", { method: "POST" });
  });

  refreshVersion().catch(() => {
    versionEl.textContent = "unknown";
  });
  refreshStatus().catch(() => {});
})();
