"""Start the optional desktop front end without writing a bytecode cache."""
import sys

sys.dont_write_bytecode = True

if __name__ == "__main__":
    from modkit.gui import start
    start()
