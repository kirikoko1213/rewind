$env:ACR_USERNAME = 'liuzxabcd'
$env:ACR_PASSWORD = '8sFyDX64C.fZxMAcx*rwq_7.3iRa*d9!'

& "$PSScriptRoot\build-and-push.ps1" --push
exit $LASTEXITCODE