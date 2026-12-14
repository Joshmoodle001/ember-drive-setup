DRIVE SETUP FOR WINDOWS 11
2.1 Preview • 14 December 2026 • x64 UEFI
=========================================

Extract the ZIP to a regular folder on your current Windows 11 PC; then
double-click DriveSetup.exe. It runs locally with no internet account,
backend, bundled ISO, installer service, updater, or telemetry. Windows
will ask once for administrator approval. This binary is not Authenticode-
signed. Verify the SHA-256 before use; do not disable Windows security.

PREVIEW STATUS: Use a disposable VM or a dedicated, backed-up test drive.
The hardware workflows can erase a WHOLE disk. Simulated checks are not
a Windows installation or proof that each ISO/firmware combination boots.
Nothing will erase a drive during Preview. Starting a job requires typing
ERASE DISK plus the validated disk number after reviewing the actual
drive model, capacity, serial (if available), and existing partitions.
No automatic reboot, default boot-order change, or OS activation bypass.

QUICK START
1. Obtain your own official Windows 11 x64 ISO and a valid license.
   https://www.microsoft.com/software-download/windows11
2. Back up the target, disconnect any unnecessary drives, and keep the
   computer on AC power. The ISO and app must not be on the destination.
3. Select a USB or spare internal SATA/NVMe/ATA/SAS drive. The active OS,
   EFI, recovery, page-file and source drives are protected. Offline,
   unhealthy, ambiguous, RAID, pooled, virtual and read-only disks are
   excluded. The internal disk needs at least 64 GB; 16 GB or more is
   recommended for USB creation. Actual fit depends on the chosen image.
4. Select the ISO, optionally enter Microsoft's SHA-256 for that exact
   download, and choose an edition. Review the plan, then Start. Do not
   remove power or unplug the target once preparation starts.
5. Reboot yourself and use your one-time UEFI boot menu.

TWO DIFFERENT MODES
USB Setup media: creates a FAT32 GPT/UEFI installer, splitting large WIMs
when required. The app erases the selected USB and prepares media; it
does not install a portable Windows desktop on the USB. The subsequent
Windows Setup still asks which destination disk to install to.
Internal drive: applies the chosen image with DISM and writes independent
EFI boot files with BCDBoot on the selected disk; an offline Recovery
configuration is attempted and any failure is reported. The direct
image-apply path does not launch the USB Windows Setup hardware checker.
That does not make incompatible hardware supported or guaranteed to boot.

OPTIONAL TPM COMPATIBILITY (USB CLEAN INSTALL ONLY)
Unchecked by default. When selected, the tool copies Microsoft Setup's
boot.wim to staging, mounts its Setup image, edits the temporary image's
offline registry, then verifies and packages the result. TPM only; the
tool does not disable Secure Boot or change the running Windows registry
configuration. It does not modify your original ISO. Boot from the
prepared USB: running setup.exe inside the existing Windows is NOT the
same path, and feature upgrades may check requirements separately.
No option adds missing CPU instructions, changes license/activation,
or guarantees support/security updates on unsupported hardware.

OPTIONAL LOCAL ACCOUNT
Unchecked by default. Provide a new account name and a unique temporary
password (12–64 printable characters, at least 3 character categories).
This provisions a local administrator in the fresh Windows image using
the documented unattended setup flow. It skips online account signup on
compatible installation media. There is no automatic login, blank
administrator password or permanent passwordless mode. Use the local
password at first sign-in. Windows may still show applicable license,
locale, device or privacy pages. The app does not try to suppress license
acceptance, add an account to an existing install, or remove an existing
account's protections. This option is not intended for S mode or managed
Autopilot / enterprise deployment.

The answer file contains a reversibly encoded temporary password. Never
reuse an existing password and keep the media private. After successful
setup, rotate the password and delete autounattend.xml from the USB (if
used). On the new installation, check Windows\Panther and its Unattend
subdirectory for residual answer files containing the temporary account
secret. Remove those only after completing setup. Logs do not include
the password; they can include local paths and drive details. Review
and redact those before sharing.

REFERENCES
- Rufus 4.16 implementation (reference only, no GPL source copied):
  https://github.com/pbatard/rufus/blob/v4.16/src/wue.c#L1196-L1298
- Microsoft: automate OOBE:
  https://learn.microsoft.com/en-us/windows-hardware/customize/desktop/automate-oobe
- Microsoft: answer file precedence and sensitive data:
  https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/windows-setup-automation-overview
- Microsoft: BCDBoot boot files and /s:
  https://learn.microsoft.com/en-gb/windows-hardware/manufacture/desktop/bcdboot-command-line-options-techref-di
- Microsoft: unsupported Windows 11:
  https://support.microsoft.com/en-gb/windows/experience/compatibility/windows-11-on-devices-that-don-t-meet-minimum-system-requirements
- First-hand report of an older HP fresh install with a keyboard problem:
  https://www.reddit.com/r/NoStupidQuestions/comments/1tzacii/has_anyone_used_rufus_to_install_windows_11/
- First-hand 25H2 repair/update hitting TPM after a prior install:
  https://github.com/pbatard/rufus/issues/2897
  These are reports about Rufus, not tests or guarantees for Drive Setup.

SOURCE / VALIDATION
Source is provided for inspection. Build-Offline.ps1 uses the built-in
x64 .NET Framework C# compiler on Windows without package downloads.
Build.ps1 is an alternate Roslyn build requiring explicit reference
assemblies. Test-Engine.ps1 parses the engine and uses mocked disks;
it does not run the real format operation. See VALIDATION.txt for the
tested and outstanding checks. Drive Setup is independent of Microsoft
and Rufus. No Windows installation media is distributed.
