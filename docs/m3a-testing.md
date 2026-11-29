# Testing the M3a shell

M3a is the first slice of the launcher in `docs/design.md` §7.1. The disk layout
is still the M2 layout: two system slots and a data partition. Version 0.3.7
opens the new launcher. A box that was still on the classic tiles is moved
to the new launcher once, on the first boot of this release. Classic tiles
stay available under Settings, Launcher.

## What you should see

The screen is one row of tiles: Plex, Games, Status, Settings. Plex starts
focused, with a gold ring. Arrows move that ring. Enter opens the tile. Esc or
Backspace from Plex, Games, Status, or Settings returns to the tiles and
leaves the focus on the tile that was opened. Settings is one screen: System,
Launcher, and Look are the left column, and the choices for that category are
on the right. The focused control has the ring. The open category, when it is
not the focused control, is a solid fill with a bar on its left edge.
F12, or a keyboard that sends the Home page key, returns to the tiles from
any of those pages. The Home button is on the inner pages, not on the tile row.

System shows Version and Check for updates as one group, then a Time zone
group. The zone in use has a mark and the word Current. Until a zone is
saved, that is the image clock. This image is UTC. The content sits under
the header, with space at the screen edges so a focus ring is not clipped.

An Xbox-style pad does the same through the input host. The D-pad and the
left stick move (the stick ignores a small deadzone, and a held direction
repeats). A selects. B goes back. Guide, or holding B and Start, goes Home
and closes Plex or a game the same way the on-screen Home button does.

There is no desktop and no browser chrome. Games still says it is a placeholder.
Plex still offers Plex HTPC, the download, or Plex Web. Status still shows the
hardware report. Settings → System still checks for an update and, when an
install finishes, says "Installed X. Reboot to start it." The progress bar
follows bytes written to the new slot. It says Downloading, then Installing
while the slot is written, then Finishing up for the boot file and the sync.
It reaches 100 only when the update is actually done.

## Switching back to the classic tiles

Settings, Launcher has two choices: New launcher and Classic tiles. A box with
no choice stored opens the new launcher. The first boot of 0.3.6 or 0.3.7 also moves a
saved classic choice over to the new launcher. Choosing classic after that
stays until someone changes it again.

## A box with no GPU

When the kernel has no i915, xe, or amdgpu (or the other desktop GPU drivers),
the session starts Chromium without the GPU and the launcher uses solid fills.
Virtio and QEMU's VGA are in that set. The mode is written to
`/run/couchbox/render-mode`.

## The look

Settings also chooses the look: TV or LCARS. The choice is a file on the data
partition, so a reboot or an update keeps it. A later theme is another
registered package, not a new set of pages. A CEC remote is a later slice.
A walk can turn on a virtual pad by creating
`/var/lib/couchbox/demo-pad` on the data partition before boot. The guest then
logs `couchbox-pad-demo:` steps on the serial console.
