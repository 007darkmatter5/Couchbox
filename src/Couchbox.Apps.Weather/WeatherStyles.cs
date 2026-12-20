namespace Couchbox.Apps.Weather;

/// <summary>Weather's own styles, sized in vw/vh like the rest of Couchbox (so they fit any TV). Focus is the same ring as everywhere: a lighter fill and a 6px blue ring, no growing.</summary>
public static class WeatherStyles
{
    public const string Css = @"
.wx { position: fixed; inset: 0; background: radial-gradient(120% 90% at 20% 0%, #14213a 0%, #0a0d16 55%, #07080c 100%); color: #f4f7fb; font-family: 'Liberation Sans', sans-serif; overflow: hidden; }
.wx h1 { outline: none; }
.wx button { appearance: none; border: 0; font-family: inherit; color: inherit; cursor: none; outline: none; }
.wx-top { position: absolute; left: 0; right: 0; top: 0; height: 9.5vh; display: flex; align-items: center; gap: 1.2vw; padding: 0 2.2vw; background: rgba(7,8,12,.82); z-index: 5; }
.wx-btn { background: #171c27; border-radius: 1.4vh; padding: 1.5vh 1.8vw; font-size: 2.6vh; white-space: nowrap; box-shadow: 0 0 0 0 transparent; }
.wx-btn.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.wx-btn.active { background: #2d4a7c; }
.wx-btn.active.focused { background: #35568f; }
.wx-pill { min-width: 20vw; max-width: 34vw; overflow: hidden; text-overflow: ellipsis; }
.wx-pill .arrow { color: #8eb6ff; padding: 0 .6vw; }
.wx-spacer { flex: 1; }
.wx-gear { width: 7vh; padding: 1.2vh 0; text-align: center; font-size: 3vh; }
.wx-gear svg { width: 3.6vh; height: 3.6vh; fill: none; stroke: #f4f7fb; stroke-width: 1.8; vertical-align: middle; }
.wx-banner { position: absolute; left: 2.2vw; right: 2.2vw; top: 10.6vh; z-index: 5; display: flex; align-items: center; gap: 1.2vw; border-radius: 1.4vh; padding: 1.3vh 1.6vw; font-size: 2.5vh; text-align: left; width: calc(100% - 4.4vw); box-sizing: border-box; box-shadow: 0 0 0 0 transparent; }
.wx-banner.warning { background: #a8231b; } .wx-banner.watch { background: #b36b00; } .wx-banner.advisory { background: #1f5fa8; } .wx-banner.other { background: #46506a; }
.wx-banner.focused { box-shadow: 0 0 0 var(--focus-ring, 6px) #fff; filter: brightness(1.12); }
.wx-banner b { font-size: 2.6vh; white-space: nowrap; }
.wx-banner .more { margin-left: auto; white-space: nowrap; opacity: .9; font-size: 2.2vh; }
.wx-banner .txt { overflow: hidden; text-overflow: ellipsis; white-space: nowrap; }
.wx-main { position: absolute; left: 0; right: 0; bottom: 0; top: 9.5vh; padding: 2vh 2.2vw 12vh; box-sizing: border-box; overflow-y: auto; overflow-x: hidden; scrollbar-width: none; scroll-padding: 10vh 0 12vh; }
.wx-main::-webkit-scrollbar, .wx-set::-webkit-scrollbar { display: none; }
.wx-main.with-banner { top: 19vh; }
.wx-note { font-size: 2.2vh; color: #c9d3e6; margin: 0 0 1vh; min-height: 3vh; }
.wx-note.bad { color: #ffcf8a; }
.wx-hero { display: flex; align-items: center; gap: 3vw; }
.wx-hero .wx-icon { width: 15vh; height: 15vh; flex: none; }
.wx-temp { font-size: 15vh; font-weight: 700; line-height: 1; letter-spacing: -.02em; }
.wx-cond { font-size: 4.2vh; font-weight: 600; }
.wx-sub { font-size: 2.8vh; color: #c9d3e6; margin-top: .6vh; }
.wx-cards { display: grid; grid-template-columns: repeat(3, 1fr); gap: 1.4vh 1.4vw; margin-top: 1.8vh; }
.wx-card { background: #171c27; border-radius: 1.6vh; padding: 1.4vh 1.4vw; min-height: 10.4vh; box-sizing: border-box; }
.wx-card .k { font-size: 2.1vh; color: #9fb0cc; text-transform: uppercase; letter-spacing: .06em; }
.wx-card .v { font-size: 4.2vh; font-weight: 700; margin-top: .6vh; }
.wx-card .d { font-size: 2.1vh; color: #c9d3e6; margin-top: .4vh; }
.wx-rest { display: flex; gap: 1.2vw; margin-top: 2.4vh; }
.wx-rest .blk { flex: 1; background: #131826; border-radius: 1.6vh; padding: 1.4vh .8vw; text-align: center; }
.wx-rest .t { font-size: 2.2vh; color: #9fb0cc; } .wx-rest .tp { font-size: 3.4vh; font-weight: 700; } .wx-rest .r { font-size: 2vh; color: #6fb7ff; }
.wx-rest .wx-icon { width: 6vh; height: 6vh; }
.wx-h2 { font-size: 2.6vh; color: #9fb0cc; margin: 2.2vh 0 1vh; font-weight: 600; }
.wx-act { margin-top: 2vh; display: flex; align-items: center; gap: 2vw; }
.wx-hours { display: flex; gap: 1vw; overflow-x: auto; padding: 1vh .6vw 1.4vh; scrollbar-width: none; }
.wx-hours::-webkit-scrollbar { display: none; }
.wx-hour { flex: none; width: 9.2vw; background: #171c27; border-radius: 1.6vh; padding: 1.4vh .4vw; text-align: center; box-shadow: 0 0 0 0 transparent; }
.wx-hour.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.wx-hour .t { font-size: 2.2vh; color: #9fb0cc; } .wx-hour .tp { font-size: 3.6vh; font-weight: 700; } .wx-hour .r { font-size: 2.1vh; color: #6fb7ff; min-height: 2.6vh; }
.wx-hour .wx-icon { width: 6.4vh; height: 6.4vh; }
.wx-days { display: flex; flex-direction: column; gap: 1vh; padding: .6vh .6vw; }
.wx-day { display: grid; grid-template-columns: 13vw 6vh 17vw 7vw 5vw 1fr 5vw; align-items: center; gap: 1vw; background: #171c27; border-radius: 1.4vh; padding: .9vh 1.4vw; font-size: 2.8vh; text-align: left; width: 100%; box-sizing: border-box; box-shadow: 0 0 0 0 transparent; }
.wx-day.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.wx-day .wx-icon { width: 5.4vh; height: 5.4vh; } .wx-day .r { color: #6fb7ff; } .wx-day .lo { color: #9fb0cc; text-align: right; } .wx-day .hi { font-weight: 700; }
.wx-bar { position: relative; height: 1.1vh; background: #263046; border-radius: 1vh; }
.wx-bar i { position: absolute; top: 0; bottom: 0; border-radius: 1vh; background: linear-gradient(90deg, #5aa7ff, #ffb347); }
.wx-map { position: absolute; inset: 0; overflow: hidden; background: #0b0e14; }
.wx-base { position: absolute; inset: 0; filter: invert(1) hue-rotate(180deg) brightness(.95) contrast(1.05) saturate(.55); }
.wx-tile { position: absolute; display: block; user-select: none; -webkit-user-drag: none; }
.wx-frame { position: absolute; inset: 0; opacity: 0; } .wx-frame.on { opacity: .82; }
.wx-pin { position: absolute; width: 2.6vh; height: 2.6vh; margin: -1.3vh 0 0 -1.3vh; border-radius: 50%; background: #ff4d6d; border: .45vh solid #fff; box-shadow: 0 0 0 .6vh rgba(255,77,109,.35); }
.wx-attr { position: absolute; right: 1vw; bottom: .6vh; font-size: 1.7vh; color: rgba(255,255,255,.75); background: rgba(7,8,12,.55); padding: .2vh .6vw; border-radius: .6vh; z-index: 3; }
.wx-bar-over { position: absolute; left: 2vw; bottom: 4vh; z-index: 4; background: rgba(7,8,12,.78); border-radius: 2vh; padding: 1.6vh 1.6vw; min-width: 44vw; }
.wx-bar-over.playing:not(.hasfocus) { opacity: .88; }
.wx-ctl { display: flex; gap: 1vw; }
.wx-ctl .wx-btn { padding: 1.2vh 1.4vw; font-size: 2.5vh; }
.wx-ts { display: flex; align-items: baseline; gap: 1.2vw; margin-top: 1.4vh; font-size: 3vh; font-weight: 700; }
.wx-ts small { font-size: 2.1vh; font-weight: 400; color: #9fb0cc; }
.wx-line { display: flex; gap: .3vw; margin-top: 1.2vh; }
.wx-line i { flex: 1; height: 1vh; border-radius: .6vh; background: #2a3347; } .wx-line i.past { background: #4a6fa5; } .wx-line i.cur { background: #8eb6ff; } .wx-line i.now { background: #ffb347; }
.wx-hint { font-size: 2vh; color: #c9d3e6; margin-top: 1vh; }
.wx-panring { position: absolute; inset: .8vh; border: .6vh solid #8eb6ff; border-radius: 1.4vh; z-index: 3; pointer-events: none; }
.wx-modal { position: absolute; inset: 0; z-index: 9; background: rgba(5,7,12,.92); display: flex; align-items: center; justify-content: center; }
.wx-modal .card { width: 80vw; height: 78vh; background: #171c27; border-radius: 2vh; padding: 3vh 3vw; box-sizing: border-box; display: flex; flex-direction: column; }
.wx-modal h2 { margin: 0 0 1.4vh; font-size: 4vh; } .wx-modal .scroll { flex: 1; overflow-y: auto; font-size: 2.7vh; line-height: 1.45; scrollbar-width: none; }
.wx-modal .al { margin-bottom: 4vh; } .wx-modal .al .pre { white-space: pre-wrap; margin: 1vh 0; } .wx-modal .al .ev { font-size: 3.2vh; }
.wx-modal .hint { margin-top: 1.4vh; font-size: 2.1vh; color: #9fb0cc; }
.wx-setup { height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center; padding-top: 2vh; }
.wx-setup h1 { font-size: 5vh; margin: 0 0 .6vh; } .wx-setup p { font-size: 2.5vh; color: #c9d3e6; margin: .4vh 0; max-width: 62vw; text-align: center; }
.wx-find { display: flex; flex-direction: column; align-items: center; gap: 1.2vh; margin-top: 1.4vh; }
.wx-zip { font-size: 7vh; letter-spacing: .5em; font-weight: 700; min-height: 8.4vh; padding: 0 1.4vw; background: #0f1320; border-radius: 1.4vh; min-width: 20vw; text-align: center; color: #fff; }
.wx-zip span.dim { color: #3b475f; }
.wx-pad { display: grid; grid-template-columns: repeat(3, 7.6vw); gap: 1vh 1vw; }
.wx-key { background: #171c27; border-radius: 1.4vh; height: 7.6vh; font-size: 3.6vh; font-weight: 700; box-shadow: 0 0 0 0 transparent; }
.wx-key.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.wx-key.go { background: #2d4a7c; }
.wx-wide { padding: 1.3vh 2vw; font-size: 2.7vh; }
.wx-results { display: flex; flex-direction: column; gap: 1vh; width: 46vw; }
.wx-results .wx-btn { text-align: left; font-size: 3vh; }
.wx-set { padding: 2.6vh 3.4vw 10vh; height: 100%; box-sizing: border-box; overflow-y: auto; scrollbar-width: none; scroll-padding: 8vh 0 10vh; }
.wx-set h1 { font-size: 5vh; margin: 0 0 2vh; }
.wx-rows { display: flex; flex-direction: column; gap: var(--space-stack, 1.6vh); align-items: flex-start; }
.wx-row { background: #171c27; border-radius: 1.6vh; padding: 1.6vh 2vw; font-size: 3vh; min-width: 42vw; text-align: left; box-shadow: 0 0 0 0 transparent; }
.wx-row.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.wx-row small { color: #9fb0cc; font-size: 2.2vh; margin-left: 1vw; }
.wx-status { font-size: 2.6vh; color: #cfe3ff; min-height: 3.4vh; margin: 1vh 0; }
.wx-spin { color: #9fb0cc; font-size: 3vh; padding: 6vh 0; text-align: center; }
.wx-icon { display: block; margin: 0 auto; }
.wx-hero .wx-icon { margin: 0; }
.wx-noterow { display: flex; align-items: center; justify-content: space-between; min-height: 7vh; }
.wx-noterow .wx-note { margin: 0; }
";
}
