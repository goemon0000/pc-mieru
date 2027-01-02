# Development stick

For finding a fault on a real PC without going back and forth with the stick:
the main PC can run commands on the PC under test, replace the program while it
runs, and try a wireless network again while the cable stays connected.

**Never give such a stick to anyone and never publish its image.** Whoever knows
the address, the port and the code on the screen is root on that PC. A usual
build contains none of this (`usb/build/test_build.py` checks it).

```sh
PCM_DEV=1 bash usb/build/build.sh root <folder>      # pcmieru-usb-dev.zip and .img
```

The bottom of the screen says "Development only", and the version ends in `+dev`.
The connection by cable begins by itself after the start and is tried again until
there is one, or until someone presses "End" or opens another page. When it is lost
later, it begins again in the same way, with a new code. The code is a new one in
every start, except after `reboot` or when they stay (below).
The start for erasing is the usual one, without any of this.

```sh
python usb/dev/client.py <address> <port> <code> "run:dmesg | tail" put:file load stick:pcmieru-usb-dev.zip reboot choose wifi
```

- `load` packs `usb/app` and `usb/collector` of this work tree. The screen starts
  again within seconds with the same port and code. If the main PC does not get
  back in within two minutes, the program before returns by itself.
- `stick:<zip>` replaces the files of the stick itself while the PC runs from it;
  they are used from the next start on. Only what differs is sent, and it is read
  back from the stick. Use a ZIP made with `PCM_DEV=1`, or the next start no longer
  takes commands. Not while a check runs. If the power fails in the moment the
  files change places, the stick may not start: the files before are in its
  folder `previous`.
- `reboot` restarts the PC and connects again with the same port and code, without
  anyone at the keyboard: `stick:<zip> reboot` tries a new image. For this the port
  and the code wait on the stick (`PCMieru/dev-once.json`); the start after it removes
  them before it uses them. Only by cable, because the password of a wireless network
  is not kept. The PC must start from the stick by itself, and the router must give it
  the same address again (they usually do).
- To reach the PC after every start without reading its screen, put a file
  `PCMieru/dev-stay.json` on the stick: `{"code": "<8 digits>", "port": <1024 to 65535>}`.
  Nothing removes it, and every connection then has that code and port; `find` in the
  place of the address looks for the PC in the network. Use digits by chance, and
  delete the file to end it: whoever reads the stick can read the code.
- SSH: put one ed25519 public key on the stick as `PCMieru/dev-ssh.pub`, made only for this
  stick; the private key stays on the main PC. No passwords. Without that file nothing
  listens. The PC makes its own key in every start, in memory. Read it through the
  connection with the code, and give it to `ssh` as a known host:
  `run:cat /run/pcmieru-dev/ssh_host.pub`. Delete the file to end it.
- `choose` opens the page for wireless networks. Someone at the keyboard chooses
  one and types the password once; `wifi` then joins it again as often as needed.
- Everything else, the password too, is in memory (`/run/pcmieru-dev`, root only) and
  gone when the power is off. Do not print the file `wifi` in that folder.
- The internal drives stay read-only at the block level, as on every stick, but
  root could change that. Do not.
