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
        self.mac = APPROVED
        self.log = []


BOARD = Board()


class FakePort:
    def close(self):
        BOARD.log.append("close")


class FakeEsp:
    CHIP_NAME = "ESP32-S3"

    def __init__(self):
        self._port = FakePort()

    def read_mac(self):
        BOARD.log.append("read_mac")
        return bytes(int(part, 16) for part in BOARD.mac.split(":"))

    def run_stub(self):
        BOARD.log.append("run_stub")
        return self

    def flash_set_parameters(self, _size):
        pass

    def flash_md5sum(self, offset, length):
        BOARD.log.append("md5")
        return hashlib.md5(bytes(length)).hexdigest()  # the fake flash is erased (zeros)


def install_fakes():
    esptool = types.ModuleType("esptool")
    esptool.__version__ = "5.3.1"
    cmds = types.ModuleType("esptool.cmds")
    cmds.detect_chip = lambda port, connect_mode, connect_attempts: (BOARD.log.append("connect"), FakeEsp())[1]
    cmds.attach_flash = lambda esp: None
    cmds.detect_flash_size = lambda esp: "16MB"
    cmds.flash_size_bytes = lambda size: 16 * 1024 * 1024
    cmds.write_flash = lambda esp, items, **kw: BOARD.log.append("write_flash")
    cmds.reset_chip = lambda esp, mode: BOARD.log.append("reset")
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

    serial.Serial = Serial
    serial.SerialException = SerialException
    sys.modules.update({"esptool": esptool, "esptool.cmds": cmds, "serial": serial})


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
            BOARD.mac, BOARD.log = APPROVED, []
            code, reply = run(helper, argv + ["--mac", APPROVED])
            assert code == 0 and reply["ok"] and reply["mac"] == APPROVED, (name, reply)
            assert BOARD.log.index("read_mac") < BOARD.log.index("run_stub"), (name, BOARD.log)
            passed += 1
            # A different board on the same port: refused on that connection, given nothing.
            BOARD.mac, BOARD.log = OTHER, []
            code, reply = run(helper, argv + ["--mac", APPROVED])
            assert code == 1 and reply == {"ok": False, "board_changed": True,
                                           "error": "a different board answered on this port"}, (name, reply)
            assert BOARD.log == ["connect", "read_mac", "close"], (name, BOARD.log)
            passed += 1
            # No approved MAC: argparse stops before connecting (no JSON line; the Loader's
            # runner refuses that). A malformed one: refused before connecting.
            BOARD.mac, BOARD.log = APPROVED, []
            try:
                run(helper, argv)
                raise AssertionError((name, "ran without --mac"))
            except SystemExit as stop:
                assert stop.code != 0 and "connect" not in BOARD.log, (name, BOARD.log)
            passed += 1
            for bad in ("0a" + APPROVED[2:], "02:00:00:00:00", APPROVED + " "):
                BOARD.mac, BOARD.log = APPROVED, []
                code, reply = run(helper, argv + ["--mac", bad])
                assert code == 1 and not reply["ok"] and "board_changed" not in reply, (name, bad, reply)
                assert "connect" not in BOARD.log, (name, bad, BOARD.log)
                passed += 1
        # identify needs no approved MAC: it is how the board is chosen.
        BOARD.mac, BOARD.log = OTHER, []
        code, reply = run(helper, ["identify", "--port", "COMX"])
        assert code == 0 and reply["mac"] == OTHER, reply
        passed += 1
    finally:
        image.unlink()
    print("Flash helper host test passed: %d cases (no device, no serial port)." % passed)


if __name__ == "__main__":
    main()
