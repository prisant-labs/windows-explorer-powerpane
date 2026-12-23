# Saves the app's logs of the last job in a run, for both runners. Every other job's logs are saved by
# the reset after it, and no reset follows the last job. The app is closed first, as the reset does, so
# the log has its shutdown lines. run-suite.ps1 -Keep writes keep-app.txt, and then the app stays open
# and its log is copied as it stands.
. C:\PowerPaneKit\world.ps1
if (-not (Test-Path 'C:\PowerPaneIO\keep-app.txt')) { Stop-DemoApp }
Save-AppLogs
