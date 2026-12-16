# SPDX-License-Identifier: GPL-2.0-or-later
"""Host test for tools/flash-helper/lu_flash_helper.py (I-285). No device, no serial port.

Fake esptool and serial modules stand in for the board, so this checks only the helper's own
logic: digests, write and boot run only on the board approved at selection (--mac), on the same
connection, and a different board on the same port gets nothing.

Run: python -I tests/flash-helper/test_lu_flash_helper.py
"""
import hashlib
import importlib.util
import io
import json
import sys
import types
from pathlib import Path

ROOT = Path(__file__).resolve().parents[2]
APPROVED = "02:00:00:00:00:01"  # made-up test values (publication-safety allow-list)
OTHER = "02:00:00:00:00:02"


class Board:
    """The board on the port, and a log of what was done to it."""

    def __init__(self):
        self.reset_to(APPROVED)

    def reset_to(self, mac, serials=None):
        self.mac = mac
        self.log = []
        # USB serial numbers the OS reports for the port, one per listing (the last one repeats);
        # None means the port is not listed (re-enumerating).
        self.serials = list(serials) if serials is not None else [mac]
        self.mac_error = False
        self.write_error = None
        self.digest_error = False
        self.reset_error = False
        self.chip = "ESP32-S3"
        self.psram = 2  # esptool get_psram_cap(): 2 = 2 MB (ESP32-S3R2, the Heltec V4), 1 = 8 MB
        self.flash = "16MB"


BOARD = Board()


class FakeClock:
    def __init__(self):
        self.now = 0.0

    def monotonic(self):
        return self.now

    def sleep(self, seconds):
        self.now += seconds


class FakePort:
    def close(self):
        BOARD.log.append("close")


class FakeEsp:
    def __init__(self):
        self._port = FakePort()
        self.CHIP_NAME = BOARD.chip

    def get_psram_cap(self):
        BOARD.log.append("psram")
        return BOARD.psram

    def read_mac(self):
        BOARD.log.append("read_mac")
        if BOARD.mac_error:
            raise OSError("MAC read failed")
        return bytes(int(part, 16) for part in BOARD.mac.split(":"))

    def run_stub(self):
        BOARD.log.append("run_stub")
        return self

    def flash_set_parameters(self, _size):
        pass

    def flash_md5sum(self, offset, length):
        BOARD.log.append("md5")
        if BOARD.digest_error:
            raise OSError("digest failed")
        return hashlib.md5(bytes(length)).hexdigest()  # the fake flash is erased (zeros)


def install_fakes():
    esptool = types.ModuleType("esptool")
    esptool.__version__ = "5.3.1"
    cmds = types.ModuleType("esptool.cmds")
    cmds.detect_chip = lambda port, connect_mode, connect_attempts: (BOARD.log.append("connect"), FakeEsp())[1]
    cmds.attach_flash = lambda esp: None
    cmds.detect_flash_size = lambda esp: BOARD.flash
    cmds.flash_size_bytes = lambda size: 16 * 1024 * 1024
    def write_flash(esp, items, **kw):
        if BOARD.write_error is not None:
            raise BOARD.write_error
        BOARD.log.append("write_flash")

    cmds.write_flash = write_flash

    def reset_chip(esp, mode):
        assert mode == "hard-reset"
        BOARD.log.append("reset")
        if BOARD.reset_error:
            raise OSError("reset failed")

    cmds.reset_chip = reset_chip
    esptool.cmds = cmds
    serial = types.ModuleType("serial")

    class SerialException(Exception):
        pass

    class Serial:
        def __init__(self, *args, **kw):
            BOARD.log.append("watch")

        def __enter__(self):
            return self

        def __exit__(self, *exc):
            return False

        def readline(self):
            return b"lu_ident partition=0x10000 self_check=PASS\n"

    class PortInfo:
        def __init__(self, serial_number):
            self.device = "COMX"
            self.serial_number = serial_number

    def comports():
        BOARD.log.append("list")
        value = BOARD.serials.pop(0) if len(BOARD.serials) > 1 else BOARD.serials[0]
        if isinstance(value, OSError):
            raise value
        return [] if value is None else [PortInfo(value)]

    tools = types.ModuleType("serial.tools")
    list_ports = types.ModuleType("serial.tools.list_ports")
    list_ports.comports = comports
    tools.list_ports = list_ports
    serial.tools = tools
    serial.Serial = Serial
    serial.SerialException = SerialException
    sys.modules.update({"esptool": esptool, "esptool.cmds": cmds, "serial": serial,
                        "serial.tools": tools, "serial.tools.list_ports": list_ports})


def load_helper():
    spec = importlib.util.spec_from_file_location("lu_flash_helper", ROOT / "tools" / "flash-helper" / "lu_flash_helper.py")
    module = importlib.util.module_from_spec(spec)
    spec.loader.exec_module(module)
    return module


def run(helper, argv):
    captured = io.StringIO()
    real, real_err = sys.__stdout__, sys.stderr
    sys.__stdout__, sys.stderr = captured, io.StringIO()
    try:
        code = helper.main(argv)
    finally:
        sys.__stdout__, sys.stderr = real, real_err
    lines = captured.getvalue().splitlines()
    assert len(lines) == 1, lines
    return code, json.loads(lines[0])


def main():
    sys.dont_write_bytecode = True
    install_fakes()
    helper = load_helper()
    image = ROOT / "tests" / "flash-helper" / "image.tmp"
    image.write_bytes(bytes(4096))
    passed = 0
    try:
        steps = {
            "digests": ["digests", "--port", "COMX", "--spans", "0x0:0x1000"],
            "write": ["write", "--port", "COMX", "--offset", "0x10000", "--file", str(image)],
            "boot": ["boot", "--port", "COMX", "--seconds", "1"],
        }
        for name, argv in steps.items():
            # The approved board: the step runs and the reply names it.
            BOARD.reset_to(APPROVED)
            code, reply = run(helper, argv + ["--mac", APPROVED])
            assert code == 0 and reply["ok"] and reply["mac"] == APPROVED, (name, reply)
            assert BOARD.log.index("read_mac") < BOARD.log.index("run_stub"), (name, BOARD.log)
            passed += 1
            # A different board on the same port: refused on that connection, given nothing.
            BOARD.reset_to(OTHER)
            code, reply = run(helper, argv + ["--mac", APPROVED])
            assert code == 1 and reply == {"ok": False, "board_changed": True,
                                           "error": "a different board answered on this port"}, (name, reply)
            assert BOARD.log == ["connect", "read_mac", "close"], (name, BOARD.log)
            passed += 1
            # No approved MAC: argparse stops before connecting (no JSON line; the Loader's
            # runner refuses that). A malformed one: refused before connecting.
            BOARD.reset_to(APPROVED)
            try:
                run(helper, argv)
                raise AssertionError((name, "ran without --mac"))
            except SystemExit as stop:
                assert stop.code != 0 and "connect" not in BOARD.log, (name, BOARD.log)
            passed += 1
            for bad in ("0a" + APPROVED[2:], "02:00:00:00:00", APPROVED + " "):
                BOARD.reset_to(APPROVED)
                code, reply = run(helper, argv + ["--mac", bad])
                assert code == 1 and not reply["ok"] and "board_changed" not in reply, (name, bad, reply)
                assert "connect" not in BOARD.log, (name, bad, BOARD.log)
                passed += 1
        # A failed MAC read releases the port and sends nothing more.
        for name, argv in steps.items():
            BOARD.reset_to(APPROVED)
            BOARD.mac_error = True
            code, reply = run(helper, argv + ["--mac", APPROVED])
            assert code == 1 and not reply["ok"] and "board_changed" not in reply, (name, reply)
            assert BOARD.log == ["connect", "read_mac", "close"], (name, BOARD.log)
            passed += 1
        boot = steps["boot"] + ["--mac", APPROVED]
        # Boot watch: the start-up log counts for the approved board only when the port's USB
        # serial number (the ESP32-S3 reports its MAC there) is the approved MAC.
        for reported in (APPROVED.replace(":", "-").lower(), APPROVED.replace(":", "")):
            BOARD.reset_to(APPROVED, [None, reported])
            code, reply = run(helper, boot)
            assert code == 0 and reply["healthy"] and reply["boot_mac"] == APPROVED, reply
            assert BOARD.log.index("reset") < BOARD.log.index("watch"), BOARD.log
            passed += 1
        # A different board on the port after the reset: stopped before its log is read.
        BOARD.reset_to(APPROVED, [OTHER])
        code, reply = run(helper, boot)
        assert code == 1 and reply.get("board_changed") is True, reply
        assert "reset" in BOARD.log and "watch" not in BOARD.log, BOARD.log
        passed += 1
        # A different board by the time the start-up lines were seen: stopped, not attributed.
        BOARD.reset_to(APPROVED, [APPROVED, OTHER])
        code, reply = run(helper, boot)
        assert code == 1 and reply.get("board_changed") is True, reply
        passed += 1
        # No USB serial number reported: the log is not attributed to the approved board.
        for serials in ([""], ["not-a-mac"], [APPROVED, None]):
            BOARD.reset_to(APPROVED, serials)
            code, reply = run(helper, boot)
            assert code == 0 and reply["boot_mac"] == "", (serials, reply)
            passed += 1
        # BaseException (for example an interrupt) during a write: one JSON refusal, port released.
        BOARD.reset_to(APPROVED)
        BOARD.write_error = KeyboardInterrupt()
        code, reply = run(helper, steps["write"] + ["--mac", APPROVED])
        assert code == 1 and not reply["ok"] and reply["error"].startswith("KeyboardInterrupt"), reply
        assert BOARD.log[-1] == "close" and "write_flash" not in BOARD.log, BOARD.log
        passed += 1
        # No wall-clock wait for re-enumeration cases.
        helper.time = FakeClock()
        # identify needs no approved MAC: it is how the board is chosen.
        BOARD.reset_to(OTHER)
        code, reply = run(helper, ["identify", "--port", "COMX"])
        assert code == 0 and reply["mac"] == OTHER and reply["psram"] == "2MB", reply
        assert BOARD.log[-5:] == ["reset", "close", "list", "list", "list"], BOARD.log
        assert BOARD.log.index("psram") < BOARD.log.index("run_stub"), BOARD.log
        passed += 1

        # I-234: only the Heltec V4's ESP32-S3R2 (2 MB PSRAM) and 16 MB flash are accepted. An
        # ESP32-S3R8 (8 MB), a chip with no or other PSRAM, other flash or another chip is refused
        # with board_not_supported before the stub runs, and nothing is read, written or watched.
        unsupported = [("psram", 1), ("psram", 0), ("psram", 3), ("psram", 4), ("flash", "8MB"), ("chip", "ESP32-C3")]
        for field, value in unsupported:
            for name, argv in [("identify", ["identify", "--port", "COMX"])] + \
                    [(n, a + ["--mac", APPROVED]) for n, a in steps.items()]:
                BOARD.reset_to(APPROVED)
                setattr(BOARD, field, value)
                helper.time = FakeClock()
                code, reply = run(helper, argv)
                assert code == 1 and reply.get("board_not_supported") is True and not reply["ok"], (field, value, name, reply)
                assert "board_changed" not in reply and "port_return_timeout" not in reply, (field, value, name, reply)
                for never in ("md5", "write_flash", "watch", "list"):
                    assert never not in BOARD.log, (field, value, name, BOARD.log)
                if field != "flash":
                    assert "run_stub" not in BOARD.log, (field, value, name, BOARD.log)
                # Only the identify inspection, which the person agreed to, restarts the board it
                # interrupted; a different chip is never sent a reset.
                restarted = name == "identify" and field != "chip"
                assert BOARD.log[-1] == "close" and BOARD.log.count("reset") == (1 if restarted else 0), (field, value, name, BOARD.log)
                passed += 1

        # Only inspection digests may restart the app. A read failure still cleans up,
        # a reset failure stops the attempt, and a swapped board gets no cleanup command.
        digest = steps["digests"] + ["--mac", APPROVED]
        BOARD.reset_to(APPROVED)
        code, reply = run(helper, digest)
        assert code == 0 and "reset" not in BOARD.log and "list" not in BOARD.log, BOARD.log
        passed += 1
        for failure in (None, "digest", "reset"):
            BOARD.reset_to(APPROVED)
            BOARD.digest_error = failure == "digest"
            BOARD.reset_error = failure == "reset"
            code, reply = run(helper, digest + ["--restart"])
            assert code == (0 if failure is None else 1) and reply["ok"] == (failure is None), reply
            expected = ["reset", "close"] + (["list"] * 3 if failure is None else [])
            assert BOARD.log[-len(expected):] == expected and BOARD.log.count("reset") == 1, BOARD.log
            passed += 1
        BOARD.reset_to(OTHER)
        code, reply = run(helper, digest + ["--restart"])
        assert code == 1 and reply["board_changed"] and BOARD.log == ["connect", "read_mac", "close"], BOARD.log
        passed += 1
        BOARD.reset_to(APPROVED)
        BOARD.mac_error = True
        code, reply = run(helper, ["identify", "--port", "COMX"])
        assert code == 1 and not reply["ok"] and BOARD.log[-2:] == ["reset", "close"], BOARD.log
        passed += 1
        # A stale entry before disappearance must not let another board command run.
        # The two inspection checksums share one connection and one restart.
        inspect = ["digests", "--port", "COMX", "--mac", APPROVED,
                   "--spans", "0:4096,65536:8192", "--restart"]
        for argv in (["identify", "--port", "COMX"], inspect):
            BOARD.reset_to(APPROVED, [APPROVED, None, OSError("busy"), "", APPROVED.replace(":", "")])
            helper.time = FakeClock()
            code, reply = run(helper, argv)
            assert code == 0 and reply["mac"] == APPROVED, reply
            assert BOARD.log.count("connect") == BOARD.log.count("reset") == 1, BOARD.log
            assert BOARD.log[BOARD.log.index("close") + 1:] == ["list"] * 7, BOARD.log
            if argv == inspect:
                assert BOARD.log.count("md5") == 2 and len(reply["spans"]) == 2, reply
            passed += 1
            for serials in ([None], [""], ["invalid"], [APPROVED, APPROVED, None]):
                BOARD.reset_to(APPROVED, serials)
                helper.time = FakeClock()
                code, reply = run(helper, argv)
                assert code == 1 and reply.get("port_return_timeout") is True, reply
                assert helper.time.now == helper.PORT_RETURN_SECONDS, helper.time.now
                assert BOARD.log.count("connect") == 1 and "watch" not in BOARD.log, BOARD.log
                passed += 1
            BOARD.reset_to(APPROVED, [None, APPROVED, OTHER])
            helper.time = FakeClock()
            code, reply = run(helper, argv)
            assert code == 1 and reply.get("board_changed") is True, reply
            assert BOARD.log.count("connect") == 1 and BOARD.log.count("list") == 3, BOARD.log
            passed += 1
    finally:
        image.unlink()
    print("Flash helper host test passed: %d cases (no device, no serial port)." % passed)


if __name__ == "__main__":
    main()
