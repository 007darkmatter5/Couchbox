import fs from "node:fs";
import vm from "node:vm";

const root = new URL("..", import.meta.url);
const js = fs.readFileSync(new URL("src/Couchbox.Core/wwwroot/js/settings.js", root), "utf8");
const css = fs.readFileSync(new URL("src/Couchbox.Core/wwwroot/css/launcher.css", root), "utf8");
const context = { console };
vm.createContext(context);
vm.runInContext(js, context);
const reduce = context.couchboxReduceUpdate;
if (typeof reduce !== "function") {
  throw new Error("couchboxReduceUpdate was not defined");
}

const running = { state: "running", message: "79%", showApply: true, showReboot: true };
const stalled = reduce(running, null, 1_000);
if (stalled.stopPolling) throw new Error("a failed poll must not stop the timer");
if (stalled.message !== "79%") throw new Error("a failed poll must keep the last progress");
if (!stalled.warning) throw new Error("a failed poll must say the refresh failed");

const done = reduce(running, {
  state: "done",
  target: "0.2.3",
  message: "Installed 0.2.3. Reboot to start it. If it does not come up healthy, the previous version boots on its own.",
  log: "line 1\nline 2\n",
}, 2_000);
if (!done.stopPolling) throw new Error("done must stop polling");
if (done.showApply) throw new Error("done must hide Update now");
if (!done.showReboot || !done.focusReboot) throw new Error("done must show and focus Reboot");
if (done.message !== "Installed 0.2.3. Reboot to start it.") throw new Error("unexpected done message: " + done.message);
if (!done.log.includes("line 2")) throw new Error("done must keep the log");

const failed = reduce(running, { state: "error", message: "The update did not install." }, 3_000);
if (!failed.stopPolling || !failed.showApply || failed.showReboot) {
  throw new Error("error must stop polling and offer Update now");
}

if (!css.includes("[hidden] { display: none !important; }")) {
  throw new Error("hidden buttons must stay hidden against display:flex");
}

console.log("update UI checks passed");
