"""Copy the notices for the Python runtime and the packaged dependencies."""

from importlib.metadata import distribution
from pathlib import Path
from shutil import copyfile
import sys


def collect(destination):
    destination.mkdir(parents=True, exist_ok=True)
    copyfile(Path(sys.base_prefix) / "LICENSE.txt", destination / "Python-LICENSE.txt")
    for package in ("s7commplus", "cryptography", "cffi", "pycparser", "pyinstaller"):
        metadata = distribution(package)
        for entry in metadata.files or ():
            if ".." in entry.parts or not entry.name.casefold().startswith(("license", "notice", "copying")):
                continue
            source = metadata.locate_file(entry)
            if source.is_file():
                output = destination / package / entry
                output.parent.mkdir(parents=True, exist_ok=True)
                copyfile(source, output)


if __name__ == "__main__":
    collect(Path(sys.argv[1]))
