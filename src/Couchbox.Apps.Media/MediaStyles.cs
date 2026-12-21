namespace Couchbox.Apps.Media;

/// <summary>Media's own styles, sized in vw/vh like the rest of Couchbox. Focus is the same ring as everywhere: a lighter fill and a blue ring, no growing.</summary>
public static class MediaStyles
{
    public const string Css = @"
.md { position: fixed; inset: 0; background: radial-gradient(120% 90% at 20% 0%, #2a1730 0%, #0d0a16 55%, #07070c 100%); color: #f4f7fb; font-family: 'Liberation Sans', sans-serif; overflow: hidden; }
.md h1 { outline: none; }
.md button { appearance: none; border: 0; font-family: inherit; color: inherit; cursor: none; outline: none; text-align: left; }
.md-top { position: absolute; left: 0; right: 0; top: 0; height: 9.5vh; display: flex; align-items: center; gap: 1.1vw; padding: 0 2.2vw; background: rgba(7,7,12,.86); z-index: 5; }
.md-title { font-size: 3.4vh; font-weight: 700; margin-right: 1.4vw; }
.md-btn { background: #1b1822; border-radius: 1.4vh; padding: 1.5vh 1.6vw; font-size: 2.5vh; white-space: nowrap; box-shadow: 0 0 0 0 transparent; text-align: center !important; }
.md-btn.focused { background: #2b2636; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-btn.active { background: #6b3a86; }
.md-btn.active.focused { background: #7a4698; }
.md-spacer { flex: 1; }
.md-gear { width: 7vh; padding: 1.2vh 0; text-align: center; }
.md-gear svg { width: 3.6vh; height: 3.6vh; fill: none; stroke: #f4f7fb; stroke-width: 1.8; vertical-align: middle; }
.md-badges { position: absolute; left: 2.2vw; right: 2.2vw; top: 10.4vh; z-index: 5; display: flex; gap: 1vw; flex-wrap: wrap; }
.md-badge { background: #b36b00; border-radius: 1.2vh; padding: .9vh 1.2vw; font-size: 2.2vh; }
.md-main { position: absolute; left: 0; right: 0; bottom: 0; top: 9.5vh; padding: 2vh 2.2vw 12vh; box-sizing: border-box; overflow-y: auto; overflow-x: hidden; scrollbar-width: none; scroll-padding: 10vh 0 12vh; }
.md-main.with-badges { top: 17vh; }
.md-main::-webkit-scrollbar, .md-set::-webkit-scrollbar { display: none; }
.md-head { font-size: 2.7vh; color: #b9a8d0; margin: 2.2vh 0 1vh .4vw; font-weight: 600; }
.md-head:first-child { margin-top: .4vh; }
.md-summary { font-size: 2.8vh; margin: .6vh .4vw 1.6vh; color: #e8dcf6; }
.md-strip { align-items: flex-start; display: flex; gap: 1.1vw; padding: .6vh .4vw; overflow-x: auto; overflow-y: hidden; scrollbar-width: none; scroll-padding: 0 4vw; }
.md-strip::-webkit-scrollbar { display: none; }
.md-grid { display: grid; grid-template-columns: repeat(6, minmax(0, 1fr)); gap: 1.6vh 1.1vw; padding: .6vh .4vw; }
.md-list { display: grid; grid-template-columns: repeat(2, minmax(0, 1fr)); gap: 1.4vh 1.1vw; padding: .5vh .4vw; }
.md-list.one { grid-template-columns: 1fr; }
.md-chips { display: flex; gap: 1vw; padding: .6vh .4vw 1vh; }
.md-poster { padding: 0; position: relative; display: block; width: 14.2vw; flex: 0 0 14.2vw; background: transparent; box-shadow: 0 0 0 0 transparent; border-radius: 1.6vh; }
.md-grid .md-poster { width: 100%; flex: none; align-self: start; }
.md-poster .art { position: relative; display: block; width: 100%; aspect-ratio: 2 / 3; border-radius: 1.4vh; overflow: hidden; background: #241d30; box-shadow: 0 0 0 0 transparent; }
.md-poster.focused .art { box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-poster .ph { overflow: hidden; overflow-wrap: anywhere; position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; text-align: center; padding: 1vh 1vw; font-size: 2.3vh; color: #b9a8d0; background: linear-gradient(160deg, #2c2240, #1a1424); }
.md-poster .pic { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; z-index: 1; }
.md-poster.stale { opacity: .45; }
.md-poster .ti { display: block; font-size: 2.3vh; font-weight: 600; margin-top: .9vh; line-height: 1.15; max-height: 5.4vh; overflow: hidden; }
.md-poster .su { display: block; font-size: 2vh; color: #b9a8d0; margin-top: .2vh; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.md-flag { position: absolute; left: .6vw; top: .8vh; z-index: 3; font-size: 1.9vh; font-weight: 700; background: #2d6a4f; border-radius: 1vh; padding: .3vh .7vw; }
.md-flag.Requested { background: #3b6fc4; } .md-flag.Pending { background: #a06a10; } .md-flag.Partly { background: #2f7f8f; }
.md-search { display: flex; align-items: center; gap: 1.2vw; background: #1b1822; border-radius: 1.6vh; padding: 1.6vh 2vw; font-size: 2.8vh; min-width: 30vw; box-shadow: 0 0 0 0 transparent; }
.md-search.focused { background: #2b2636; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-search svg { width: 3.4vh; height: 3.4vh; fill: none; stroke: #f4f7fb; stroke-width: 2; }
.md-search small { color: #b9a8d0; font-size: 2.2vh; }
.md-chip { background: #1b1822; border-radius: 3vh; padding: 1.2vh 2vw; font-size: 2.5vh; box-shadow: 0 0 0 0 transparent; }
.md-chip.on { background: #6b3a86; }
.md-chip.focused { box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-row { display: flex; gap: 1.2vw; align-items: stretch; background: #1b1822; border-radius: 1.6vh; padding: 1.2vh 1.2vw; box-shadow: 0 0 0 0 transparent; width: 100%; box-sizing: border-box; min-height: 12vh; }
.md-row.focused { background: #2b2636; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-row.stale { opacity: .45; }
.md-row .th { position: relative; flex: 0 0 5.6vw; width: 5.6vw; aspect-ratio: 2 / 3; border-radius: 1vh; overflow: hidden; background: #241d30; align-self: center; }
.md-row .th .pic { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; z-index: 1; }
.md-row .th .ph { overflow: hidden; overflow-wrap: anywhere; position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; font-size: 1.8vh; color: #b9a8d0; text-align: center; }
.md-row .tx { flex: 1; min-width: 0; display: flex; flex-direction: column; justify-content: center; }
.md-row .nm { font-size: 2.7vh; font-weight: 600; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.md-row .s2 { font-size: 2.2vh; color: #b9a8d0; margin-top: .4vh; white-space: nowrap; overflow: hidden; text-overflow: ellipsis; }
.md-row .mk { display: inline-block; font-size: 1.9vh; background: #2d6a4f; border-radius: 1vh; padding: .2vh .6vw; margin-left: .8vw; vertical-align: middle; }
.md-row .st { font-size: 2.2vh; color: #cfe3ff; margin-top: .4vh; }
.md-bar { height: 1.8vh; background: #2c2640; border-radius: 1vh; margin: 1vh 0 .2vh; overflow: hidden; }
.md-bar i { display: block; height: 100%; background: linear-gradient(90deg, #a65fd0, #e0a8ff); border-radius: 1vh; }
.md-bar.paused i { background: #6b6678; } .md-bar.stuck i { background: #c47a1a; }
.md-empty { color: #b9a8d0; font-size: 3vh; padding: 6vh 0; text-align: center; }
.md-center { height: 100%; display: flex; flex-direction: column; align-items: center; justify-content: center; padding: 9vh 6vw 0; text-align: center; }
.md-center h1 { font-size: 5vh; margin: 0 0 1.2vh; } .md-center p { font-size: 2.6vh; color: #d9cce9; margin: .5vh 0; max-width: 64vw; }
.md-center .addr { font-size: 4.4vh; color: #fff; font-weight: 700; margin: 1vh 0; }
.md-center .qr { width: 27vh; height: 27vh; margin: 1.6vh 0; border-radius: 1.2vh; overflow: hidden; }
.md-center .qr svg { width: 100%; height: 100%; display: block; }
.md-modal { position: absolute; inset: 0; z-index: 9; background: rgba(6,5,10,.94); display: flex; align-items: center; justify-content: center; }
.md-card { width: 72vw; max-height: 82vh; background: #1b1822; border-radius: 2vh; padding: 3.4vh 2.6vw; box-sizing: border-box; display: flex; gap: 2.6vw; }
.md-card .big { flex: 0 0 18vw; width: 18vw; aspect-ratio: 2 / 3; border-radius: 1.4vh; overflow: hidden; background: #241d30; position: relative; align-self: flex-start; }
.md-card .big .pic { position: absolute; inset: 0; width: 100%; height: 100%; object-fit: cover; z-index: 1; }
.md-card .big .ph { position: absolute; inset: 0; display: flex; align-items: center; justify-content: center; padding: 1vh; text-align: center; font-size: 2.4vh; color: #b9a8d0; }
.md-card .info { flex: 1; min-width: 0; display: flex; flex-direction: column; }
.md-card h2 { margin: 0 0 1vh; font-size: 4.2vh; }
.md-card .facts { font-size: 2.4vh; color: #cfc0e2; margin-bottom: 1.4vh; }
.md-card .ov { font-size: 2.4vh; line-height: 1.35; color: #e8e0f2; max-height: 24vh; overflow: hidden; }
.md-card .tag { display: inline-block; align-self: flex-start; font-size: 2.2vh; font-weight: 700; background: #2d6a4f; border-radius: 1vh; padding: .4vh .9vw; margin-bottom: 1.2vh; }
.md-card .tag.Requested { background: #3b6fc4; } .md-card .tag.Pending { background: #a06a10; } .md-card .tag.Partly { background: #2f7f8f; }
.md-card .btns { display: flex; gap: 1.2vw; margin-top: auto; padding-top: 2vh; }
.md-card .note { font-size: 2.4vh; margin-top: 1.4vh; color: #bff0cf; } .md-card .note.bad { color: #ffc99a; }
.md-pick { width: 46vw; background: #1b1822; border-radius: 2vh; padding: 3vh 2.4vw; box-sizing: border-box; max-height: 86vh; overflow-y: auto; scrollbar-width: none; }
.md-pick h2 { margin: 0 0 1.4vh; font-size: 3.6vh; }
.md-pick .opt { display: flex; align-items: center; justify-content: space-between; gap: 1vw; background: #241f2e; border-radius: 1.4vh; padding: 1.3vh 1.4vw; margin: .9vh 0; font-size: 2.6vh; box-shadow: 0 0 0 0 transparent; width: 100%; box-sizing: border-box; }
.md-pick .opt.focused { background: #2f2940; box-shadow: 0 0 0 var(--focus-ring, 6px) #8eb6ff; }
.md-pick .opt.off { opacity: .55; }
.md-pick .opt .box { width: 2.8vh; height: 2.8vh; border: .4vh solid #b9a8d0; border-radius: .6vh; display: inline-block; vertical-align: middle; margin-right: 1vw; }
.md-pick .opt .box.on { background: #8eb6ff; border-color: #8eb6ff; }
.md-pick .opt small { color: #b9a8d0; font-size: 2.1vh; }
.md-kb { position: absolute; inset: 0; z-index: 10; background: rgba(6,5,10,.97); display: flex; align-items: center; justify-content: center; }
.md-set { padding: 2.6vh 3.4vw 10vh; height: 100%; box-sizing: border-box; overflow-y: auto; scrollbar-width: none; }
.md-set h1 { font-size: 5vh; margin: 0 0 1.4vh; }
.md-rows { display: flex; flex-direction: column; gap: 1.2vh; align-items: flex-start; }
.md-srow { background: #1b1822; border-radius: 1.6vh; padding: 1.5vh 2vw; font-size: 2.9vh; min-width: 50vw; display: flex; justify-content: space-between; gap: 3vw; }
.md-srow .good { color: #8fe0b0; } .md-srow .bad { color: #ffc99a; } .md-srow .off { color: #b9a8d0; }
.md-note { font-size: 2.3vh; color: #b9a8d0; margin: 2vh 0; max-width: 70vw; }
.md-addr { font-size: 3.4vh; font-weight: 700; margin: .6vh 0; }
";
}
