(function () {
  CouchboxInput.attach({
    onAction(action) {
      if (action === "Back" || action === "Home") location.href = "/";
    },
  });
})();
