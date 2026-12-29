"""Entry point for python -B Tools/ModKit."""
import sys

sys.dont_write_bytecode = True

from modkit.cli import main

raise SystemExit(main())
