@echo off
rem Publishes the current version as a GitHub release, which running copies then update to.
rem First: raise AssemblyVersion in Update.cs, commit and push. Then run this.
call "%~dp0build.cmd" || exit /b 1
for /f %%v in ('powershell -NoProfile -Command "[Reflection.AssemblyName]::GetAssemblyName('%~dp0ClaudeSessions.exe').Version.ToString(3)"') do set V=%%v
gh release create v%V% "%~dp0ClaudeSessions.exe" --repo talkspan/claude-sessions --title "v%V%" --generate-notes
