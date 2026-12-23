"""Build the pinned esptool wheel from its pinned source archive, byte for byte.

Usage: python -I build_esptool_wheel.py <sdist> <setuptools wheel> <work dir> <output dir> <source date epoch>

Build-LoaderInstaller.ps1 checks both inputs against tools/flash-runtime-inputs.json first and
runs this with the pinned embeddable CPython: another Python can compress the same files
differently. Package-LoaderRuntime.ps1 then refuses a wheel that does not match its pin.
"""
import os
import sys
import tarfile
import zipfile

sdist, setuptools_wheel, work, output, epoch = sys.argv[1:6]
output = os.path.abspath(output)
backend = os.path.abspath(os.path.join(work, "setuptools"))
source = os.path.abspath(os.path.join(work, "source"))
with zipfile.ZipFile(setuptools_wheel) as archive:
    archive.extractall(backend)
with tarfile.open(sdist) as archive:
    archive.extractall(source, filter="data")
folders = os.listdir(source)
if len(folders) != 1:
    sys.exit("The esptool source archive must contain exactly one folder.")

os.environ["SOURCE_DATE_EPOCH"] = str(int(epoch))
sys.path.insert(0, backend)
os.chdir(os.path.join(source, folders[0]))
from setuptools import build_meta  # noqa: E402  (needs the path above)

print("built", build_meta.build_wheel(output))
