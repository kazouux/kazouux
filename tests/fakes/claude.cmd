@echo off
rem Faux Claude Code pour les tests sous Windows : imite le shim npm (claude.cmd) qui lance un script node.
node "%~dp0fake-claude.mjs" %*
