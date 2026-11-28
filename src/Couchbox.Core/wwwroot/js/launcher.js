// TODO(M3): replace this static launcher with the Blazor + MudBlazor app.
(function () {
  const dialog = document.getElementById("plex-dialog");
  const message = document.getElementById("plex-message");
  const status = document.getElementById("statusline");

  function setMessage(text) {
    message.textContent = text;
  }

  async function openPlex() {
    setMessage("Checking Plex.");
    dialog.hidden = false;
    document.querySelector("#plex-dialog button").focus();
    const response = await fetch("/api/apps/plex", { method: "POST" });
    const body = await response.json();
    if (body.mode === "htpc" || body.mode === "web") {
      setMessage(body.message || "Opening Plex.");
      return;
    }
    setMessage(body.message || "Plex HTPC is not installed yet.");
  }

  async function install() {
    setMessage("Downloading Plex HTPC. This can take a few minutes.");
    await fetch("/api/apps/plex/install", { method: "POST" });
    const timer = setInterval(async () => {
      const response = await fetch("/api/apps/plex/install");
      const body = await response.json();
      if (body.state === "running") {
        setMessage(body.tail || "Downloading Plex HTPC.");
        return;
      }
      clearInterval(timer);
      if (body.state === "done") {
        setMessage("Plex HTPC is installed. Opening it.");
        await fetch("/api/apps/plex", { method: "POST" });
        return;
      }
      setMessage(body.tail || "The download did not finish. You can open Plex Web instead.");
    }, 2000);
  }

  async function openWeb() {
    setMessage("Opening Plex Web.");
    const response = await fetch("/api/apps/plex/web", { method: "POST" });
    const body = await response.json();
    setMessage(body.message || "Opening Plex Web.");
  }

  document.getElementById("tile-plex").addEventListener("click", () => {
    openPlex().catch((error) => setMessage(String(error)));
  });
  document.querySelector("[data-plex='install']").addEventListener("click", () => {
    install().catch((error) => setMessage(String(error)));
  });
  document.querySelector("[data-plex='web']").addEventListener("click", () => {
    openWeb().catch((error) => setMessage(String(error)));
  });
  document.querySelector("[data-plex='cancel']").addEventListener("click", () => {
    dialog.hidden = true;
    document.getElementById("tile-plex").focus();
  });

  CouchboxInput.attach({
    onAction(action) {
      if (action === "Back" && !dialog.hidden) {
        dialog.hidden = true;
        document.getElementById("tile-plex").focus();
      }
    },
  });

  fetch("/api/health")
    .then((response) => response.json())
    .then((body) => {
      status.textContent = "Launcher " + (body.version || "");
    })
    .catch(() => {
      status.textContent = "The launcher service isn't answering.";
    });
})();
