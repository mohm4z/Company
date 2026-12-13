"""Entry point for every factory hook: python run.py <EventName>. Standard library only."""
import os
import sys

sys.path.insert(0, os.path.dirname(os.path.dirname(os.path.abspath(__file__))))

from factory import hooks  # noqa: E402

if __name__ == "__main__":
    sys.exit(hooks.main(sys.argv[1] if len(sys.argv) > 1 else ""))
