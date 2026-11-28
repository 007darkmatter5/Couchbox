# GEEKOM IT15 (optional)

The default Couchbox image does not special-case this machine. Kernel 6.9 and
later already know the Arrow Lake-H Arc iGPU (PCI `7d51`) in `i915`. Build
with this profile only if that GPU stays dark, or if you want the M1
comparison that forces `i915` and keeps `xe` off it:

```bash
./build.sh --profile geekom-it15
```

That copies `modprobe.d/arc-i915.conf` into the image. It does not change
anything else.

To try `xe` for a single boot, do not rebuild. At the boot menu, press `e`
and add:

```text
xe.force_probe=7d51 i915.force_probe=!7d51
```

The reference boot notes for this PC are in `docs/m1-testing.md`.
