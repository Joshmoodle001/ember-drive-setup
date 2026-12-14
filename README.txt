DRIVE SETUP 3.0 — GUIDED PREVIEW
================================

1. Unzip the entire download. Open DriveSetup.exe.
2. Allow the Windows administrator prompt. The app needs it to inspect the
   ISO and devices. Approving that prompt does not erase a drive.
3. Browse to a Windows 11 x64 ISO, then click Continue.
4. Choose Create a setup USB or Install Windows on a spare drive.
   Pick the physical drive yourself and choose a Windows edition if asked.
5. Verify the model, size and disk number on the Review screen.
   Choose View details to see the partitions and selected options.
   Nothing is written until after you type ERASE DISK followed by that
   disk's number and then choose Erase and start.

Both tasks erase the entire selected physical drive. Make a backup first.
A setup USB starts Windows Setup; a spare drive receives Windows directly.
After success the app tells you which drive to select at the next boot.
It does not reboot or change the default boot order.

The running Windows disk, the app's disk and the ISO's disk are protected.
Other blocked disks are omitted from the picker. There is no preselected target.
If you change drives after checking, the installer checks the identity again.

More options is optional. Standard installation is the default. SHA-256
verification needs a hash from a source you trust; recognising the ISO is
not a checksum check. The USB-only compatibility setting does not change
this PC's firmware or guarantee support and updates. A local administrator
still needs its temporary password at first sign-in. Prepare a USB with a
local account only if you can keep it private; the answer file contains a
recoverable password. Remove leftovers after setup and change the password.
The app does not install a licence or provide automatic sign-in.

This is an unsigned preview for x64 Windows. The ISO is not included.
See VALIDATION.txt for what was and was not tested. Never change Windows
security settings solely to open this download. To rebuild on Windows,
run Source\Build-Offline.ps1 from a trusted local copy.
