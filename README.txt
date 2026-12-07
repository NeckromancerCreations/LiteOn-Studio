LiteOn Studio 1.0   (for the Lite On LH 20A1P)

RUN
Extract the zip, then double click LiteOnStudio.exe and accept the administrator prompt.
The exe is unsigned, so Windows may warn you. You can rebuild it from source with build.bat
(uses the compiler already in Windows). Nothing else needs to be downloaded.

STATUS
Built and tested only against the built in Demo drive. Nothing has run on real hardware or on Windows.

TEST CHECKLIST WHEN THE DRIVES ARRIVE
1. Connect each drive. Record model, firmware and serial (Save full report).
2. Disc tab with a pressed DVD, a DVD+R, a DVD minus R and a dual layer disc. Check media ID and layer break against ImgBurn.
3. Read speed + surface scan on a good disc.
4. Error scan at 4x on a burned disc. Compare the shape with your PX 760A scan. Absolute numbers will differ.
5. FE/TE on a recorded disc.
6. Compare tab: stock scan against EOHT scan, same media and speed.
7. Send me the Log tab text for anything that fails.

FIRMWARE
BIN tab: inspect, search, hex view, compare, edit bytes or text, save as a new file with a change log.
Internal checksums are NOT recalculated, so do not flash an edited image unless you accept losing that drive.
Probe drive buffer: experimental, read only. The drive may refuse. Even a result is not a verified backup. Never flash it.
Update tab: launches the firmware's own flasher EXE after model checks, and logs the file fingerprint.
There is no direct BIN read or write using MediaTek vendor commands, because I have no verified protocol for this chipset.

NOT INCLUDED
Jitter, beta, TA and POF (the QPxTool Lite On code does not provide them). Blu ray scans.
CD error scans use only the newer Lite On command.

FILES
Scans, flash history and probes are saved in Documents\LiteOnStudio.

LICENSE
Scan commands are ported from QPxTool (Gennady Kozlov and contributors). GPL, see LICENSE.txt. Source is in src.
