# Protocols

All traffic goes through Windows HID. The keyboard exposes a vendor collection with **65-byte feature reports**
(report ID 0 + 64 bytes, usage page `FF13` on the keyboards seen so far). Screen keyboards also expose a collection
with **4097-byte output reports** (report ID 0 + 4096 bytes, usage page `FF68`).

## MCU firmware: Sonix ROM ISP

**Entering the bootloader:** send the feature report `AA 55 A5 5A FF 00 33 CC` (rest zero) to the command
interface. The vendor firmware jumps into the SN32F2xx ROM ISP. The ISP **keeps the same USB session**, so the
VID/PID don't change and there is no re-enumeration. From the outside the keyboard just looks frozen.

**Requests** are 64 bytes: `CMD AA 55 00 ARG…`. **Replies** (read with `HidD_GetFeature`) start with the 32-bit value
`0x0055AA00 | CMD` followed by the status `0xFAFAFAFA` (ACK).

| CMD | Name | Arguments | Reply |
|---|---|---|---|
| `01` | version | none | `[8]` family, `[9]` chip id, `[11]` revision, `[14..15]` code security (`0000`/`FFFF` = CS0, `5A5A` = CS1, `A5A5` = CS2, `55AA` = CS3) |
| `03` | set code security | `[6..7]` = `FFFF` for CS0 | ACK |
| `04` | erase | `[4..5]` first page, `[8..9]` page count (1 KB pages) | `[8..9]` checksum (0 when blank) |
| `05` | program | `[4..7]` start chunk, `[8..11]` chunk count; then that many raw 64-byte reports | after the data: `[8..9]` checksum, `[60..63]` last word written |
| `06` | checksum | none | `[8..9]` 16-bit sum of all little-endian words |
| `07` | return to user mode | none | (starts the firmware, no reply needed) |

Known chips: family 32 / id 5 = SN32F29x, 256 KB.

## Screen graphics: SPI flash vendor command

Commands are 64-byte packets on the command interface starting with `04`, each followed by a `HidD_GetFeature`
read that echoes it.

1. `04 18`: enter flash mode. Retry until the read-back starts with `04 18` (the keyboard needs about 1.5 s).
2. `04 38 00 00 00 00 00 00 LO HI`: start a write of `HI:LO` 4 KB blocks. The firmware always starts at SPI address 0.
3. For each block: write one 4097-byte output report on the data interface, then wait for one input report (ack).
4. `04 02`: apply.
5. `04 F0`: finalize.

There's no read-back command, so the only way to "back up" the screen flash is to keep the image you wrote.
