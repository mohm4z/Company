@echo off
rem The factory CLI on PATH (the launcher adds this folder). Standard library Python only; -B writes no __pycache__ into the kit.
set "PYTHONPATH=%~dp0.."
python -B -m factory %*
