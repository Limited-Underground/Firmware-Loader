# SPDX-License-Identifier: GPL-2.0-or-later
# Limited Underground flash helper: a separate program the Firmware Loader starts.
# It uses Espressif's esptool (GPL-2.0-or-later) as a library, so it carries the same
# licence and ships beside the Loader, never inside it. Design: L7 step 1 (D-063).
#
# Every run prints exactly one JSON line on stdout and nothing else; all esptool
# output goes to stderr. One connection, one attempt, no retries. It never erases
# the whole chip and never changes flash mode, frequency or size.
#
#   list                                         passive: USB serial ports (no device I/O)
#   identify --port P                            inspect chip, MAC, PSRAM, flash size, then restart
#   digests  --port P --mac M --spans O:L[,...] [--restart]  chip MD5 of each span
#   write    --port P --mac M --offset O --file F  write one image, esptool MD5 check
#   boot     --port P --mac M --seconds S        hard reset, then watch the start-up log
#
# The Loader asks before inspection. Connecting interrupts the app and runs a RAM stub.
# Only preparatory reads request a restart. Update digests must not boot an unverified image.
# I-285: digests, write and boot take the MAC approved at selection (--mac) and check it on
# this same connection before anything else; a different board gets nothing and the reply is
# {"ok": false, "board_changed": true}. Their replies carry the MAC that answered.
# boot then watches the start-up log on a new connection. That connection is bound by the USB
# serial number Windows reports for the port: the ESP32-S3's built-in USB serial reports its MAC
# there. It is read before each reopen and again once the start-up lines are seen; a different
# MAC stops with board_changed, a missing one leaves "boot_mac" empty (not attributed).
# I-234: every connection also requires the ESP32-S3R2 (2 MB built-in PSRAM, read from the
# PSRAM_CAP eFuse) and 16 MB flash of the Heltec V4. Any other chip, PSRAM size or flash size
# is refused before the stub runs or anything is written: {"ok": false, "board_not_supported": true}.
# An ESP32-S3R8 uses GPIO33-37 for PSRAM, and the V4 firmware drives GPIO36.
import argparse
import contextlib
import json
import re
import sys
import time

REQUIRED_ESPTOOL = "5.3.1"
REQUIRED_CHIP = "ESP32-S3"
REQUIRED_FLASH = "16MB"
# esptool 5.3.1 ESP32S3ROM.get_psram_cap(): 0 none, 1 = 8 MB, 2 = 2 MB, 3 = 16 MB, 4 = 4 MB.
REQUIRED_PSRAM_CAP = 2
REQUIRED_PSRAM = "2MB"
SECTOR = 4096
PORT_RETURN_SECONDS = 8
PORT_POLL_SECONDS = 0.2
BOOT_LOADED = "Loaded app from partition at offset 0x10000"
BOOT_HEALTHY = "companion boot self-check PASS"
# Trail PR #245: repeated after the self-check and with every heartbeat, so it survives a late port reopen.
BOOT_IDENT = "lu_ident "
BOOT_IDENT_HEALTHY = ("partition=0x10000", "self_check=PASS")
MAC_FORM = re.compile(r"\A[0-9A-F]{2}(?::[0-9A-F]{2}){5}\Z")


class BoardChanged(Exception):
    """A different board answered than the one approved at selection."""


class PortReturnTimeout(Exception):
    """Windows did not report the inspected board back on its original port."""


class BoardNotSupported(Exception):
    """The board answered, but its chip, built-in PSRAM or flash size is not the Heltec V4's."""


def emit(obj):
    sys.__stdout__.write(json.dumps(obj, separators=(",", ":"), sort_keys=True) + "\n")
    sys.__stdout__.flush()


def number(text):
    value = int(text, 0)
    if value < 0 or value > 0xFFFFFFFF:
        raise ValueError("out of range")
    return value


def mac_of(esp):
    return ":".join("%02X" % b for b in esp.read_mac())


def approved_mac(text):
    if not MAC_FORM.match(text):
        raise ValueError("mac")
    return text


@contextlib.contextmanager
def connect(port, expected_mac=None, *, restart=False):
    import esptool
    from esptool import cmds
    if esptool.__version__ != REQUIRED_ESPTOOL:
        raise RuntimeError("esptool version " + esptool.__version__)
    esp = cmds.detect_chip(port=port, connect_mode="default-reset", connect_attempts=1)
    try:
        if esp.CHIP_NAME != REQUIRED_CHIP:
            raise BoardNotSupported("chip " + esp.CHIP_NAME)
        # I-285: bind this connection to the approved board before the stub, any read or any write.
        if expected_mac is not None and mac_of(esp) != expected_mac:
            raise BoardChanged()
        # Never reset a mismatched board on exit. Once the chip and any supplied MAC
        # match, leave download mode on this same connection even if a probe fails.
        try:
            # I-234: an eFuse register read in the ROM loader, before the stub; nothing is changed.
            psram = esp.get_psram_cap()
            if psram != REQUIRED_PSRAM_CAP:
                raise BoardNotSupported("PSRAM code " + str(psram))
            esp = esp.run_stub()
            cmds.attach_flash(esp)
            size = cmds.detect_flash_size(esp)
            if size != REQUIRED_FLASH:
                raise BoardNotSupported("flash size " + str(size))
            esp.flash_set_parameters(cmds.flash_size_bytes(size))
            yield esp
        finally:
            if restart:
                cmds.reset_chip(esp, "hard-reset")
    finally:
        esp._port.close()


def port_mac(port):
    """The MAC the OS reports as the port's USB serial number, "" if none, None if the port is gone."""
    from serial.tools import list_ports
    for p in list_ports.comports():
        if p.device == port:
            serial_number = (p.serial_number or "").upper().replace("-", ":")
            if re.fullmatch(r"[0-9A-F]{12}", serial_number):
                serial_number = ":".join(serial_number[i:i + 2] for i in range(0, 12, 2))
            return serial_number if MAC_FORM.match(serial_number) else ""
    return None


def attributed(reported, mac):
    """True if the port reports the approved MAC, False if it reports none; a different MAC stops."""
    if reported and reported != mac:
        raise BoardChanged()
    return reported == mac


def wait_for_return(port, mac):
    """Passively confirm the same USB identity after closing the reset connection."""
    deadline = time.monotonic() + PORT_RETURN_SECONDS
    matches = 0
    # Windows can briefly list the old port, or finish re-enumerating between polls.
    # Require three consecutive matches without insisting we observed disappearance.
    while True:
        remaining = deadline - time.monotonic()
        if remaining <= 0:
            raise PortReturnTimeout()
        time.sleep(min(PORT_POLL_SECONDS, remaining))
        if time.monotonic() >= deadline:
            raise PortReturnTimeout()
        try:
            reported = port_mac(port)
        except OSError:
            reported = None
        matches = matches + 1 if attributed(reported, mac) else 0
        if matches == 3 and time.monotonic() < deadline:
            return


def cmd_list(_args):
    from serial.tools import list_ports
    ports = [{"port": p.device, "vid": p.vid, "pid": p.pid, "serial": p.serial_number or ""}
             for p in list_ports.comports() if p.vid is not None]
    return {"ok": True, "ports": sorted(ports, key=lambda p: p["port"])}


def cmd_identify(args):
    with connect(args.port, restart=True) as esp:
        result = {"ok": True, "chip": esp.CHIP_NAME, "mac": mac_of(esp), "psram": REQUIRED_PSRAM, "flash": REQUIRED_FLASH}
    wait_for_return(args.port, result["mac"])
    return result


def parse_spans(text):
    spans = []
    for part in text.split(","):
        offset, length = part.split(":")
        offset, length = number(offset), number(length)
        if length == 0 or offset + length > 16 * 1024 * 1024:
            raise ValueError("span")
        spans.append((offset, length))
    if not spans or len(spans) > 256:
        raise ValueError("span count")
    return spans


def cmd_digests(args):
    spans = parse_spans(args.spans)
    mac = approved_mac(args.mac)
    with connect(args.port, mac, restart=args.restart) as esp:
        out = [{"offset": o, "length": n, "md5": esp.flash_md5sum(o, n).upper()} for o, n in spans]
        result = {"ok": True, "spans": out, "mac": mac_of(esp)}
    if args.restart:
        wait_for_return(args.port, mac)
    return result


def cmd_write(args):
    import hashlib
    from esptool import cmds
    offset = number(args.offset)
    mac = approved_mac(args.mac)
    with open(args.file, "rb") as handle:
        image = handle.read()
    if offset % SECTOR or not image or len(image) % SECTOR:
        raise ValueError("image must be sector aligned and a whole number of sectors")
    expected = hashlib.md5(image).hexdigest().upper()
    with connect(args.port, mac) as esp:
        # write_flash erases only the sectors it writes and checks the chip's MD5 after writing;
        # it raises on a mismatch. Flash parameters are kept as they are.
        cmds.write_flash(esp, [(offset, image)], flash_freq="keep", flash_mode="keep", flash_size="keep")
        actual = esp.flash_md5sum(offset, len(image)).upper()
        return {"ok": actual == expected, "offset": offset, "length": len(image), "md5": actual, "mac": mac_of(esp)}


def cmd_boot(args):
    import serial
    from esptool import cmds
    seconds = float(args.seconds)
    if not 1 <= seconds <= 120:
        raise ValueError("seconds")
    mac = approved_mac(args.mac)
    with connect(args.port, mac) as esp:
        answered = mac_of(esp)
        cmds.reset_chip(esp, "hard-reset")
    deadline = time.monotonic() + seconds
    loaded = healthy = False
    bound = True
    lines = 0
    while time.monotonic() < deadline and not (loaded and healthy):
        reported = port_mac(args.port)
        if reported is None:
            time.sleep(0.2)  # the USB port re-enumerates after reset
            continue
        bound = attributed(reported, mac) and bound
        try:
            with serial.Serial(args.port, 115200, timeout=0.5) as link:
                while time.monotonic() < deadline and not (loaded and healthy):
                    raw = link.readline()
                    if not raw:
                        continue
                    lines += 1
                    text = raw.decode("utf-8", "replace")
                    loaded = loaded or BOOT_LOADED in text
                    healthy = healthy or BOOT_HEALTHY in text
                    if BOOT_IDENT in text and all(part in text for part in BOOT_IDENT_HEALTHY):
                        loaded = healthy = True
        except (OSError, serial.SerialException):
            time.sleep(0.2)  # the USB port re-enumerates after reset
    if loaded and healthy:
        bound = attributed(port_mac(args.port), mac) and bound
    return {"ok": True, "loaded": loaded, "healthy": healthy, "lines": lines, "mac": answered,
            "boot_mac": mac if bound else ""}


def main(argv):
    parser = argparse.ArgumentParser(prog="lu_flash_helper")
    sub = parser.add_subparsers(dest="command", required=True)
    sub.add_parser("list")
    for name in ("identify", "digests", "write", "boot"):
        p = sub.add_parser(name)
        p.add_argument("--port", required=True)
        if name != "identify":
            p.add_argument("--mac", required=True)
        if name == "digests":
            p.add_argument("--spans", required=True)
            p.add_argument("--restart", action="store_true")
        if name == "write":
            p.add_argument("--offset", required=True)
            p.add_argument("--file", required=True)
        if name == "boot":
            p.add_argument("--seconds", required=True)
    args = parser.parse_args(argv)
    handler = {"list": cmd_list, "identify": cmd_identify, "digests": cmd_digests,
               "write": cmd_write, "boot": cmd_boot}[args.command]
    try:
        with contextlib.redirect_stdout(sys.stderr):
            result = handler(args)
    except PortReturnTimeout:
        result = {"ok": False, "port_return_timeout": True, "error": "board did not return after restart"}
    except BoardChanged:
        result = {"ok": False, "board_changed": True, "error": "a different board answered on this port"}
    except BoardNotSupported as error:
        result = {"ok": False, "board_not_supported": True, "error": "not the supported board: " + str(error)[:100]}
    except BaseException as error:  # esptool may raise FatalError or call sys.exit
        result = {"ok": False, "error": type(error).__name__ + ": " + str(error)[:300]}
    emit(result)
    return 0 if result.get("ok") else 1


if __name__ == "__main__":
    sys.exit(main(sys.argv[1:]))
