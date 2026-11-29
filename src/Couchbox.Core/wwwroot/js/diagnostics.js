(function () {
  const report = document.getElementById("report");
  async function load(refresh) {
    report.textContent = refresh ? "Collecting a new hardware report." : "Collecting the hardware report.";
    const url = refresh ? "/api/diagnostics?refresh=1" : "/api/diagnostics";
    const response = await fetch(url, { signal: AbortSignal.timeout(45000) });
    report.textContent = await response.text();
  }
  document.getElementById("save").addEventListener("click", () => {
    load(true).catch((error) => {
      report.textContent = String(error);
    });
  });
  load().catch((error) => {
    report.textContent = String(error);
  });
})();
