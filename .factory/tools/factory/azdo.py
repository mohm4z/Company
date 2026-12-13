"""The factory's one Azure DevOps client: pinned to one project, the token never printed or logged.

On a person's PC the token is the person's, read from the env file (FACTORY_ENV, or pilot/.secrets/pilot.env beside the factory
folder); nothing runs in a pipeline. A token reaches the whole organisation, so the pin is the factory's: a call naming
any other project is refused before anything is sent.
"""
import base64
import io
import json
import os
import urllib.error
import urllib.parse
import urllib.request

from . import envfile

API = "7.1"


class Refused(Exception):
    """A call the factory never makes: another project, or no token."""


def _env_file():
    path = envfile.find()
    if not path:
        raise Refused("no env file: set FACTORY_ENV")
    return path


def _load():
    vals = {}
    for line in io.open(_env_file(), encoding="utf-8"):
        line = line.strip()
        if line and not line.startswith("#") and "=" in line:
            k, v = line.split("=", 1)
            vals[k.strip()] = v.strip()
    if not vals.get("AZDO_PAT"):
        raise Refused("no token in the env file")
    return vals


_ENV = _load()
ORG, PROJECT = _ENV["AZDO_ORG"], _ENV["AZDO_PROJECT"]
_AUTH = "Basic " + base64.b64encode((":" + _ENV["AZDO_PAT"]).encode()).decode()
del _ENV


def call(method, path, project=None, body=None, org_level=False, version=API, timeout=30, content_type=None, host=None,
         team=None):
    """path is relative to the pinned project (or to the organisation when org_level). Any other project is refused.
    host "vssps": the organisation's identity service (identities), org level only. team: a team of the pinned project,
    by name or id, for the team-scoped APIs (work/teamsettings/...); None is the project's default team."""
    if project is not None and project != PROJECT:
        raise Refused("project %r is not the pinned project" % project)
    if host not in (None, "vssps"):
        raise Refused("host %r is not one the factory calls" % host)
    if team is not None and (host or org_level):
        raise Refused("a team is named only within the pinned project")
    if host:
        base = "https://vssps.dev.azure.com/%s" % ORG
    else:
        base = "https://dev.azure.com/%s" % ORG + ("" if org_level else "/" + PROJECT)
        if team is not None:
            base += "/" + urllib.parse.quote(str(team), safe="")
    sep = "&" if "?" in path else "?"
    url = "%s/_apis/%s%sapi-version=%s" % (base, path, sep, version)
    data = None if body is None else json.dumps(body).encode()
    req = urllib.request.Request(url, data=data, method=method)
    req.add_header("Authorization", _AUTH)
    req.add_header("Accept", "application/json")
    if data is not None:
        req.add_header("Content-Type", content_type or ("application/json-patch+json" if isinstance(body, list) else "application/json"))
    try:
        with urllib.request.urlopen(req, timeout=timeout) as r:
            raw = r.read()
            return r.status, (json.loads(raw) if raw else None)
    except urllib.error.HTTPError as e:
        try:
            msg = json.loads(e.read()).get("message", "")
        except Exception:
            msg = ""
        return e.code, {"message": msg[:300]}
