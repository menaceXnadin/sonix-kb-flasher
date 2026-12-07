# sonix-kb-flasher

A small Windows command-line tool (`skbflash`) that flashes keyboards built on **Sonix SN32F2xx** chips over the
normal USB cable. You don't need to open the case, short pins or use the vendor's updater.

It does three jobs:

| | What it does | How |
|---|---|---|
| **`isp`** | The keyboard's **MCU firmware** (the program that scans keys, runs lighting, draws the screen) | Asks the vendor firmware to jump into the chip's built-in ROM bootloader, then erases, programs and **verifies** the flash |
| **`extract`** | Nothing; it **reads** a vendor firmware-updater `.exe` and saves the stock firmware inside it as a `.bin` | Opens the `.exe` as data only (nothing runs), finds the firmware-sized resource and checks it against the checksum the updater stores |
| **`spi`** | The **screen graphics** on keyboards with a small TFT screen (boot animation, icons, backgrounds), stored on a separate SPI flash chip | Uses the keyboard's own "write graphics" vendor command; the MCU firmware is not touched |

Many keyboards from AULA, AJAZZ and other brands use these chips and the same vendor driver family.
`skbflash list` tells you whether yours exposes the interface this tool needs.

> **Warning:** flashing firmware can brick a keyboard. Read [docs/GUIDE.md](docs/GUIDE.md) first, especially the
> part about having a known-good firmware image **before** you start. This tool cannot read the existing firmware
> back out of the chip.

## Tested on

| Keyboard | USB ID | Chip | `isp` | `spi` |
|---|---|---|---|---|
| AULA NOVA75 | `0C45:800A` | SN32F290 (family 32, id 5) | ✅ flashed + verified many times | ✅ full 7.4 MB image |

`extract` was tested on the AULA NOVA75 v1.17 updater: the output is byte-identical to the image the updater flashes.

Other keyboards with the same chip and vendor firmware should work. If you try one, please open an issue with the
output of `skbflash list` and `skbflash isp info`, so it can be added to this table.

## Quick start

```text
skbflash list                                  # find your keyboard and its interfaces
skbflash extract Vendor_Updater.exe            # copy the stock firmware out of the brand's updater (your backup)
skbflash isp info                              # read-only: chip type, security level, flash checksum
skbflash isp flash my_firmware.bin             # dry run: checks the file, sends nothing
skbflash isp flash my_firmware.bin --yes       # erase + program + verify, then start the firmware
skbflash spi flash screen.bin --yes            # write screen graphics from SPI address 0
skbflash isp exit                              # recovery: leave the bootloader if a flash was interrupted
```

When more than one keyboard is plugged in, add `--dev VID:PID` (for example `--dev 0C45:800A`).

## Build

Requires the .NET 8 SDK on Windows.

```text
dotnet publish src/skbflash -c Release -r win-x64 --self-contained false -p:PublishSingleFile=true -o publish
```

Prebuilt binaries are on the Releases page.

## Safety features

- Every write needs `--yes`. Without it you get a dry run that only checks the file.
- The MCU is only flashed when the bootloader reports a chip from the known list **and** the image size matches its
  flash size exactly. Unknown chips need `--force`.
- After programming, the device's own checksum and last word are compared with the file. On a mismatch the keyboard
  is left in the bootloader, so you can simply flash again.
- The SPI writer waits for the keyboard to confirm flash mode before sending anything.

## Documentation

- [docs/GUIDE.md](docs/GUIDE.md): step by step: finding your keyboard, getting a firmware image, flashing, recovery
- [docs/PROTOCOL.md](docs/PROTOCOL.md): the USB protocols, for developers

## Credits

- ROM ISP protocol: [SonixFlasherC](https://github.com/SonixQMK/SonixFlasherC) by the SonixQMK project (GPL-3.0).
  The ISP part of this tool is a port of it to the keyboard's HID feature interface.
- Screen (SPI) flash protocol: [AULA-F108-PRO-Reverse-Engineering](https://github.com/AuRoN89/AULA-F108-PRO-Reverse-Engineering)
  by AuRoN89 (CC BY 4.0).

## License

GPL-3.0, see [LICENSE](LICENSE). Not affiliated with Sonix, AULA, AJAZZ or any keyboard maker. Brand names are used only to
describe compatibility.
