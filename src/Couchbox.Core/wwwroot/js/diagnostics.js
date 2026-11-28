(function () {
  const report = document.getElementById("report");
  async function load() {
    report.textContent = "Collecting the hardware report.";
    const response = await fetch("/api/diagnostics");
    report.textContent = await response.text();
  }
  document.getElementById("save").addEventListener("click", () => {
    load().catch((error) => {
      report.textContent = String(error);
    });
  });
  load().catch((error) => {
    report.textContent = String(error);
  });
})();
