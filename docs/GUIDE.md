# Guide

## 0. Before you start

- **Use the USB cable.** Wireless dongles can't reach the bootloader. On tri-mode keyboards, switch to wired mode.
- **Close the vendor's keyboard app** (and any other keyboard software). It holds the same interface open and may
  send commands in the middle of a flash.
- **Have a known-good firmware image first.** The ROM bootloader can't read the existing firmware back, so
  there is no "backup" step. Your restore path is the vendor's own firmware:
  - Download the brand's firmware updater (`*.exe` "firmware update" tool) for your exact model and run
    `skbflash extract Updater.exe`. It saves the stock firmware as a `.bin` without running the updater. It prints
    the keyboard ID the updater is for (compare with `skbflash list`) and whether the image matches the checksum the
    updater stores. If `extract` says the file isn't supported, run it with `--list` and open an issue.
  - Keep a copy of the updater too: it is the brand's own restore path.
  - Write down the checksum `skbflash isp info` reports **before** flashing anything. Re-flashing the original image
    should give the same number back.
- Use a laptop on battery or a desktop that won't sleep. Don't unplug during a flash.

## 1. Find your keyboard

```text
skbflash list
```

You should see your keyboard with lines like these (exact usage numbers vary):

```text
0C45:800A  <product name>  [Sonix command interface found]
    page 0001 usage 0006  ...                              (normal keyboard)
    page FF13 usage ....  ...  feature  65  <- commands / ISP
    page FF68 usage ....  ...  out 4097     <- screen data
```

- `<- commands / ISP` is required for both `isp` and `spi`.
- `<- screen data` only exists on keyboards with a screen and is required for `spi`.
- If nothing shows up, run `skbflash list --all` and look for your keyboard's VID:PID. If it has a 65-byte feature
  interface on another usage page, pass it with `--cmd-page`.

## 2. Check the chip (read-only)

```text
skbflash isp info
```

This sends the reboot-to-bootloader command, prints the chip and its flash checksum, and starts the firmware again.
The keyboard stops typing for a second or two. If it reports an unknown chip, **stop here** and open an issue with
the output.

## 3. Flash firmware

```text
skbflash isp flash firmware.bin          # dry run
skbflash isp flash firmware.bin --yes    # real
```

Steps: lower code security (if needed), erase, blank check, program, verify checksum + last word, start the firmware.
It takes about 30 seconds for 256 KB.

**Checksum tip for modified firmware:** some vendor tools and firmware compare the image's 16-bit word sum with a
fixed value. If you patch a firmware, keep the word sum the same as the original. Change one unused halfword to
compensate, and check with `skbflash isp flash file.bin` (dry run), which prints it.

## 4. Flash screen graphics

```text
skbflash spi flash screen.bin --yes
```

- The keyboard always writes from **SPI address 0**: the image replaces everything from 0 up to its own length,
  and nothing after it.
- The layout (where the boot animation, icons and backgrounds live) is decided by the keyboard's firmware. Start from
  a dump or a known image for your model and edit it; don't invent a layout.
- A full 7 MB image takes about 5 minutes.

## 5. Recovery

| Situation | What to do |
|---|---|
| A flash stopped or failed verification, keyboard doesn't type | It is still in the bootloader on the same USB connection. Run the same `isp flash` command again, with `--no-reboot` if the reboot step complains. |
| You want it to type again without flashing | `skbflash isp exit` |
| Flashed firmware boots but misbehaves | Flash the original image (or run the vendor updater) |
| Keyboard unplugged after the erase step | Untested. With empty flash, Sonix chips normally start straight into the ROM bootloader, which may show up under a different USB ID (check `skbflash list --all`, then use `--dev` and `--no-reboot`). The vendor updater may also be able to recover it. |
| Screen shows garbage after an SPI flash | Re-flash a correct image. The MCU firmware isn't affected, so typing still works. |
