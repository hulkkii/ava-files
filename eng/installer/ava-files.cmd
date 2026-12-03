@echo off
rem Opens a folder, or a file's folder with the file selected, in Ava Files. The installer adds this folder to the user PATH.
start "" "%~dp0..\AvaFiles.Desktop.exe" %*
