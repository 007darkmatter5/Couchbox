# Testing the M3a shell

M3a is the first slice of the launcher in `docs/design.md` §7.1. The disk layout
is still the M2 layout: two system slots and a data partition. Version 0.3.0
opens the Blazor launcher instead of the static tile page.

## What you should see

The screen is one row of tiles: Plex, Games, Status, Settings. Plex starts
focused, with a gold ring. Arrows move that ring. Enter opens the tile. Esc or
Backspace goes back. F12, or a keyboard that sends the Home page key, returns
to the tiles. The gold Home button is still in the corner.

There is no desktop and no browser chrome. Games still says it is a placeholder.
Plex still offers Plex HTPC, the download, or Plex Web. Status still shows the
hardware report. Settings → System still checks for an update and, when an
install finishes, says "Installed X. Reboot to start it."

## Switching back to the classic tiles

Settings has two launcher choices: New launcher and Classic tiles. The choice
is stored on the data partition, so an update or a rollback does not clear it.
A box with no choice stored opens the new launcher. Classic tiles remain one
choice away.

## Not in this slice

A controller, the LCARS theme, and a CEC remote are later slices. The TV theme
is the only theme, and pages take their colors from it so the next theme does
not require page edits. No release is published for 0.3.0 until Mark asks.
