// Cage shows a single window, so the launcher cannot paint a button on top of
// Plex Web. This script inserts one. The launcher pages already have a button,
// so it stays out of the way there.
(function () {
  if (location.hostname === "127.0.0.1" || location.hostname === "localhost") {
    return;
  }

  function install() {
    if (document.getElementById("couchbox-home")) {
      return;
    }
    const button = document.createElement("button");
    button.id = "couchbox-home";
    button.type = "button";
    button.textContent = "Home";
    button.addEventListener("click", (event) => {
      event.preventDefault();
      event.stopPropagation();
      chrome.runtime.sendMessage({ type: "home" });
    });
    (document.documentElement || document.body).appendChild(button);
  }

  install();
  setInterval(install, 2000);
})();
