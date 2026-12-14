# Drive Setup 3.0 — Guided Preview

[Download the Windows preview](https://ember-drive-setup.vercel.app/) · [Quick start](README.txt) · [Verification](VALIDATION.txt)

1. **Windows file:** Browse to a Microsoft Windows 11 x64 ISO.
2. **Destination:** Choose a setup USB or a direct installation on a spare drive. Pick the physical disk and edition.
3. **Review:** Check the model, size, and disk number. The final action requires typing the exact erase phrase separately.

Drive Setup opens with the normal Windows administrator prompt to inspect images and drives. No disk is automatically selected. The Windows disk, application disk, and ISO disk are protected by the unchanged installation engine. **Both modes erase the entire chosen physical drive.** The app does not reboot or change the default boot order.

The standard flow hides checksum verification, the offline local-administrator option, and USB-only compatibility settings under **More options**. See the quick start for precautions.

This is an unsigned x64 Windows preview. An ISO and Windows licence are not included. The mocked safety checks passed, but physical installation and first boot are not yet verified. Use `src/Build-Offline.ps1` to build on Windows.
