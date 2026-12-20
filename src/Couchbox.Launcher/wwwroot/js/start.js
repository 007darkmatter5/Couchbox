// Starts Blazor with a quick reconnect (0.6.60). When the launcher restarts (a new Store app opens its screens at the next start)
// the page used to retry at Blazor's own pace: ten tries with no wait, then one every 5 seconds, then every 30 seconds. A restart
// takes longer than the ten quick tries, so the page waited out up to 5 seconds after the launcher was already back. Now it tries
// every quarter of a second, and as soon as the new launcher answers (it does not know the old circuit) the page reloads.
Blazor.start({
  circuit: {
    reconnectionOptions: {
      maxRetries: 1200,
      retryIntervalMilliseconds: function (previousAttempts) {
        return previousAttempts < 4 ? 0 : 250;
      },
    },
  },
});
