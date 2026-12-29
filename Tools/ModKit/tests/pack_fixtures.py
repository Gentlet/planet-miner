"""Shared immutable inputs for the loader matrix, CLI examples and Python tests."""
from pathlib import Path
from zipfile import ZipFile

FIXTURES = Path(__file__).resolve().parent / "fixtures"
SOUNDING = FIXTURES / "Sounding-1.0.0.zip"
EXPANSION = FIXTURES / "Sounding-1.1.0.zip"


def sounding_manifest():
    with ZipFile(SOUNDING) as pack:
        return pack.read("sounding/manifest.json")
