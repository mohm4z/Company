"""Where a person's token file is: FACTORY_ENV, else pilot/.secrets/pilot.env in a folder above the factory. Reads nothing
inside it, so the Azure client and factory doctor name the same file without loading a token."""
import os


def find():
    """The env file's path, or None when there is none."""
    if os.environ.get("FACTORY_ENV"):
        return os.environ["FACTORY_ENV"]
    here = os.path.dirname(os.path.abspath(__file__))
    for _ in range(6):
        here = os.path.dirname(here)
        cand = os.path.join(here, ".secrets", "pilot.env")
        if os.path.exists(cand):
            return cand
    return None
