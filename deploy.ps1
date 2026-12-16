# Deploys to Fly with the app version in the footer: the Fly release this deploy becomes (e.g. v18) and the git
# commit ("*" appended when files that go into the image have uncommitted changes: fly deploy builds from the working tree).
# Extra arguments go to fly deploy, e.g. .\deploy.ps1 --ha=false
$ErrorActionPreference = 'Stop'
$app = 'oncall-scheduler'

$releases = fly releases --json --app $app | ConvertFrom-Json
$next = ($releases | Measure-Object -Property Version -Maximum).Maximum + 1
$version = "v$next"

$commit = (git -C $PSScriptRoot rev-parse --short HEAD).Trim()
if (git -C $PSScriptRoot status --porcelain -- src web deploy Dockerfile OnCallScheduler.slnx) { $commit = "$commit*" }

Write-Host "Deploying $version ($commit)"
# fly writes progress to stderr, which Windows PowerShell 5.1 would turn into a terminating error under 'Stop'.
$ErrorActionPreference = 'Continue'
fly deploy --app $app --build-arg "APP_VERSION=$version" --build-arg "APP_COMMIT=$commit" @args
exit $LASTEXITCODE
