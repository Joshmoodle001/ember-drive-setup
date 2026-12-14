# Drive Setup for Windows 11

**2.1 Preview** · Portable x64 Windows utility for fresh UEFI installations.

[Download the preview](https://ember-drive-setup.vercel.app/) · [ZIP checksum](https://ember-drive-setup.vercel.app/Drive-Setup-2.1-Preview.zip.sha256) · [Validation record](VALIDATION.txt)

Extract the ZIP and run `DriveSetup.exe` from a regular folder on a Windows 11 x64 PC. It runs locally, asks for one Windows elevation, and does not download Windows or require an online account. Supply your own [official Windows 11 ISO](https://www.microsoft.com/software-download/windows11) and license.

- **Bootable USB:** Build FAT32/UEFI Setup media. Choose the actual install disk manually when booted from the USB.
- **Spare internal drive:** Apply an edition directly with DISM and write boot files to the selected disk only. Boot using the one-time UEFI menu.
- **Optional setup:** Verify the ISO SHA-256, pre-create a local account, or enable the TPM-only compatibility option for a fresh install from USB. The local account still has a password. No auto-logon, firmware changes, activation bypass, or in-place upgrade.

> **Destructive preview:** Use only a disposable VM or an explicitly backed-up spare test drive. Preview is read-only; proceeding requires typing the exact erase phrase. USB boot and first Windows boot are not yet verified. Unsupported Windows installations may not receive support or updates. The binary is unsigned; verify its hash.

## Build and test

On x64 Windows, run `src/Build-Offline.ps1` using Windows PowerShell to build with the installed .NET Framework C# compiler. `src/Build.ps1` is an alternate Roslyn build. `src/Test-Engine.ps1` runs mocked safety checks only. [Setup and password-file handling](README.txt) and the [validation record](VALIDATION.txt) explain the remaining live tests. The Vercel page is static; the installer never needs it after download.

Rufus’s [v4.16 Setup image handling](https://github.com/pbatard/rufus/blob/v4.16/src/wue.c#L1196-L1298) was a reference, not bundled software. Local account provisioning follows Microsoft’s [unattended OOBE documentation](https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/automate-oobe). No Microsoft or Rufus affiliation. This repository contains no Windows image or account-specific answer file.
