// Single-window guard (0.6.2). Browser keys like Ctrl+T and Ctrl+N cannot be stopped by a page, so a
// second tab or window opens on the launcher (NewTabPageLocation). Only one launcher page may hold the
// "couchbox-main" lock; a page that cannot get it for about 2 seconds closes itself.
(function () {
  if (!navigator.locks || !navigator.locks.request) {
    return;
  }
  var deadline = Date.now() + 2000;
  var granted = false;
  function tryOnce() {
    navigator.locks
      .request("couchbox-main", { ifAvailable: true }, function (lock) {
        if (!lock) {
          return false;
        }
        granted = true;
        document.documentElement.style.visibility = "";
        // Hold the lock for the life of the page.
        return new Promise(function () {});
      })
      .then(function (result) {
        if (granted || result !== false) {
          return;
        }
        if (Date.now() < deadline) {
          document.documentElement.style.visibility = "hidden";
          setTimeout(tryOnce, 250);
        } else {
          window.close();
        }
      })
      .catch(function () {});
  }
  tryOnce();
})();
