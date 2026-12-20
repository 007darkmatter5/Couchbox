namespace Couchbox.Apps.Home;

/// <summary>Home's own styles, sized in vw/vh like the rest of Couchbox. Focus is the same ring as everywhere: a lighter fill and a blue ring, no growing.</summary>
public static class HomeStyles
{
    public const string Css = @"
.hm { position: fixed; inset: 0; background: radial-gradient(120% 90% at 20% 0%, #162536 0%, #0a0d16 55%, #07080c 100%); color: #f4f7fb; font-family: 'Liberation Sans', sans-serif; overflow: hidden; }
.hm h1 { outline: none; }
.hm button { appearance: none; border: 0; font-family: inherit; color: inherit; cursor: none; outline: none; text-align: left; }
.hm-top { position: absolute; left: 0; right: 0; top: 0; height: 9.5vh; display: flex; align-items: center; gap: 1.2vw; padding: 0 2.2vw; background: rgba(7,8,12,.82); z-index: 5; }
.hm-btn { background: #171c27; border-radius: 1.4vh; padding: 1.5vh 1.8vw; font-size: 2.6vh; white-space: nowrap; box-shadow: 0 0 0 0 transparent; text-align: center !important; }
.hm-btn.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.hm-btn.active { background: #2d4a7c; }
.hm-btn.active.focused { background: #35568f; }
.hm-title { font-size: 3.4vh; font-weight: 700; margin-right: 1.6vw; }
.hm-spacer { flex: 1; }
.hm-gear { width: 7vh; padding: 1.2vh 0; text-align: center; }
.hm-gear svg { width: 3.6vh; height: 3.6vh; fill: none; stroke: #f4f7fb; stroke-width: 1.8; vertical-align: middle; }
.hm-dot { width: 1.6vh; height: 1.6vh; border-radius: 50%; background: #4cc38a; }
.hm-dot.bad { background: #ff9a3c; }
.hm-stale { position: absolute; left: 2.2vw; right: 2.2vw; top: 10.4vh; z-index: 5; background: #b36b00; border-radius: 1.4vh; padding: 1.2vh 1.6vw; font-size: 2.4vh; }
.hm-main { position: absolute; left: 0; right: 0; bottom: 0; top: 9.5vh; padding: 2vh 2.2vw 12vh; box-sizing: border-box; overflow-y: auto; overflow-x: hidden; scrollbar-width: none; scroll-padding: 12vh 0 12vh; }
.hm-main::-webkit-scrollbar, .hm-set::-webkit-scrollbar { display: none; }
.hm-main.with-stale { top: 18vh; }
.hm-main.stale .hm-tile { opacity: .55; }
.hm-room { font-size: 2.6vh; color: #9fb0cc; margin: 2.4vh 0 1vh .4vw; font-weight: 600; }
.hm-room:first-child { margin-top: .4vh; }
.hm-grid { display: grid; gap: 1.6vh 1.2vw; padding: .5vh .4vw; }
.hm-grid.c4 { grid-template-columns: repeat(4, 1fr); }
.hm-grid.c3 { grid-template-columns: repeat(3, 1fr); }
.hm-tile { position: relative; background: #171c27; border-radius: 1.8vh; padding: 1.8vh 1.2vw; min-height: 14vh; box-sizing: border-box; display: flex; flex-direction: column; justify-content: space-between; width: 100%; box-shadow: 0 0 0 0 transparent; overflow: hidden; }
.hm-tile.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.hm-tile.on { background: #2a2a1c; } .hm-tile.on.focused { background: #38371f; }
.hm-tile.unavail { opacity: .5; }
.hm-tile .ic { width: 4.4vh; height: 4.4vh; fill: none; stroke: #9fb0cc; stroke-width: 1.7; stroke-linecap: round; stroke-linejoin: round; }
.hm-tile.on .ic { stroke: #ffd36b; }
.hm-tile .nm { font-size: 2.7vh; font-weight: 600; margin-top: 1vh; line-height: 1.15; max-height: 6.4vh; overflow: hidden; }
.hm-tile .st { font-size: 2.2vh; color: #c9d3e6; margin-top: .4vh; }
.hm-tile .fl { position: absolute; right: 1vw; top: 1vh; font-size: 2.2vh; font-weight: 700; background: #2d6a4f; border-radius: 1vh; padding: .4vh .8vw; }
.hm-tile .fl.bad { background: #a8231b; }
.hm-cell { position: relative; display: flex; }
.hm-chip { position: absolute; right: .9vw; bottom: 1.2vh; background: #2d4a7c; border-radius: 1vh; padding: .6vh 1vw; font-size: 2vh; box-shadow: 0 0 0 0 transparent; }
.hm-chip.focused { background: #35568f; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.hm-cam { padding: 0; min-height: 21vh; }
.hm-cam .pic { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; z-index: 1; background: #0b0e15; }
.hm-cam .nopic { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; font-size: 2.3vh; color: #9fb0cc; background: #0f1320; }
.hm-cam .cap { position: absolute; left: 0; right: 0; bottom: 0; z-index: 2; background: linear-gradient(transparent, rgba(0,0,0,.78)); padding: 2vh 1vw 1vh; font-size: 2.5vh; font-weight: 600; }
.hm-climate .tp { font-size: 6vh; font-weight: 700; line-height: 1; }
.hm-climate .tg { font-size: 2.3vh; color: #c9d3e6; margin-top: .6vh; }
.hm-note { font-size: 2.3vh; color: #9fb0cc; margin: 2vh .5vw; }
.hm-empty { color: #9fb0cc; font-size: 3vh; padding: 6vh 0; text-align: center; }
.hm-center { height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 9vh 6vw 0; text-align: center; }
.hm-center h1 { font-size: 5vh; margin: 0 0 1.4vh; } .hm-center p { font-size: 2.6vh; color: #c9d3e6; margin: .6vh 0; max-width: 64vw; }
.hm-center .addr { font-size: 3.6vh; color: #fff; font-weight: 700; margin: 1.2vh 0; }
.hm-modal { position: absolute; inset: 0; z-index: 9; background: rgba(5,7,12,.93); display: flex; align-items: center; justify-content: center; }
.hm-card { width: 52vw; background: #171c27; border-radius: 2vh; padding: 4vh 3vw; box-sizing: border-box; text-align: center; }
.hm-card h2 { margin: 0 0 1vh; font-size: 4vh; }
.hm-card .big { font-size: 13vh; font-weight: 700; line-height: 1; margin: 1.4vh 0; }
.hm-card .sub { font-size: 2.8vh; color: #c9d3e6; margin: .6vh 0; }
.hm-card .hint { font-size: 2.2vh; color: #9fb0cc; margin-top: 2.4vh; }
.hm-bar { height: 2.2vh; background: #263046; border-radius: 1.2vh; margin: 2vh 0; overflow: hidden; }
.hm-bar i { display: block; height: 100%; background: linear-gradient(90deg, #ffb347, #ffe08a); border-radius: 1.2vh; }
.hm-full { position: absolute; inset: 0; z-index: 9; background: #000; display: flex; align-items: center; justify-content: center; }
.hm-full img { position: relative; z-index: 1; max-width: 100%; max-height: 100%; width: 100%; height: 100%; object-fit: contain; }
.hm-full .cap { position: absolute; left: 0; right: 0; top: 0; padding: 2.4vh 2.4vw; font-size: 3.2vh; font-weight: 700; background: linear-gradient(rgba(0,0,0,.7), transparent); z-index: 3; }
.hm-full .foot { position: absolute; left: 0; right: 0; bottom: 0; padding: 2vh 2.4vw; font-size: 2.2vh; color: #c9d3e6; background: linear-gradient(transparent, rgba(0,0,0,.7)); z-index: 3; }
.hm-full .nopic { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; font-size: 4vh; color: #9fb0cc; }
.hm-pin { position: absolute; inset: 0; z-index: 12; background: rgba(7,8,12,.97); display: flex; align-items: center; justify-content: center; }
.hm-set { padding: 2.6vh 3.4vw 10vh; height: 100%; box-sizing: border-box; overflow-y: auto; scrollbar-width: none; scroll-padding: 8vh 0 10vh; }
.hm-set h1 { font-size: 5vh; margin: 0 0 1.4vh; }
.hm-rows { display: flex; flex-direction: column; gap: 1.4vh; align-items: flex-start; }
.hm-row { background: #171c27; border-radius: 1.6vh; padding: 1.5vh 2vw; font-size: 2.9vh; min-width: 50vw; box-shadow: 0 0 0 0 transparent; }
.hm-row.focused { background: #222a3b; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.hm-row small { color: #9fb0cc; font-size: 2.2vh; margin-left: 1vw; }
.hm-note { font-size: 2.2vh; color: #9fb0cc; }
.hm-status { font-size: 2.6vh; color: #cfe3ff; margin: 1vh 0 1.6vh; max-width: 80vw; }
";
}
