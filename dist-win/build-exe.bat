@echo off
setlocal
REM Builds self-contained devdoctor.exe on Windows using Node.js 22+ and postject
copy /Y "%ProgramFiles%\nodejs\node.exe" "%~dp0devdoctor.exe"
npx postject "%~dp0devdoctor.exe" NODE_SEA_BLOB "%~dp0sea-prep.blob" --sentinel-fuse NODE_SEA_FUSE_fce680ab2cc467b6e072b8b5df1996b2
echo Created devdoctor.exe
