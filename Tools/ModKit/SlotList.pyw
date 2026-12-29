"""Open the optional read-only slot inspector."""
import sys

sys.dont_write_bytecode = True

if __name__ == "__main__":
    from modkit.slot_gui import start
    start()
