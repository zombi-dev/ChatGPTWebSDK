param([string]$BuildRoot, [switch]$SkipTests)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Push-Location $PSScriptRoot
try {
    $taskBuildArguments = @()
    if ($BuildRoot) { $taskBuildArguments = @('-p:ChatGPTWebBuildRoot=' + [IO.Path]::GetFullPath($BuildRoot)) }
    $taskVersion = (Get-Content -LiteralPath (Join-Path $PSScriptRoot 'VERSION') -Raw).Trim()
    if ($taskVersion -notmatch '^\d+\.\d+\.\d+$') { throw 'VERSION must contain a three-part release version.' }
    if (!$SkipTests) { & ./test.ps1 -BuildRoot $BuildRoot }
    dotnet run --project examples/Native -c Release -- --check
    if ($LASTEXITCODE -ne 0) { throw 'Native example failed.' }
    # No --live flag here. The README demo must build and exit without starting a sign-in.
    dotnet run --project examples/PlanThreads -c Release --no-launch-profile
    if ($LASTEXITCODE -ne 0) { throw 'PlanThreads offline check failed.' }
    $taskDist = Join-Path $PSScriptRoot "artifacts/dist/$taskVersion"
    # Build into a unique empty directory so stale outputs from older versions cannot enter an archive.
    $taskStage = Join-Path $PSScriptRoot ("artifacts/dist/staging-" + [guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $taskStage -Force | Out-Null
    node extensions/chatgpt-auth/build.mjs
    if ($LASTEXITCODE -ne 0) { throw 'Extension build failed.' }
    dotnet build ChatGPTWebSdk.sln -c Release --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'Build failed.' }
    dotnet pack src/ChatGPTWebSdk/ChatGPTWebSdk.csproj -c Release --no-build -o $taskStage/packages --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'Packaging failed.' }
    dotnet pack src/ChatGPTWebSdk.OpenAI/ChatGPTWebSdk.OpenAI.csproj -c Release --no-build -o $taskStage/packages --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'OpenAI replacement package failed.' }
    dotnet pack src/ChatGPTWebSdk.Native/ChatGPTWebSdk.Native.csproj -c Release --no-build -o $taskStage/packages --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'Native OpenAI integration package failed.' }
    dotnet publish src/ChatGPTWebSdk.Proxy/ChatGPTWebSdk.Proxy.csproj -c Release --no-build -o $taskStage/proxy --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'Proxy publication failed.' }
    dotnet publish src/ChatGPTWebSdk.OpenAI/ChatGPTWebSdk.OpenAI.csproj -c Release --no-build -o $taskStage/sdk --nologo @taskBuildArguments
    if ($LASTEXITCODE -ne 0) { throw 'SDK DLL publication failed.' }
    New-Item -ItemType Directory -Path "$taskStage/sdk/QuickStart" -Force | Out-Null
    Copy-Item -Path examples/QuickStart/*.cs, examples/QuickStart/*.csproj -Destination "$taskStage/sdk/QuickStart"
    foreach ($guide in @('MIGRATION','GUIDE','AUTHENTICATION','HAR_GUIDE','NATIVE_SDK','VERIFICATION')) {
        Copy-Item -LiteralPath "docs/$guide.md" -Destination "$taskStage/sdk/$guide.md"
    }
    Copy-Item -LiteralPath docs/PACKAGE.md -Destination $taskStage/sdk/README.md
    Copy-Item -LiteralPath LICENSE -Destination $taskStage/sdk/LICENSE
    Copy-Item -LiteralPath third_party/openai-dotnet/LICENSE -Destination $taskStage/sdk/LICENSE.openai-dotnet
    Copy-Item -LiteralPath third_party/modelcontextprotocol/LICENSE -Destination $taskStage/sdk/LICENSE.modelcontextprotocol
    Copy-Item -LiteralPath docs/MCP.md -Destination $taskStage/sdk/MCP.md
    Copy-Item -LiteralPath third_party/modelcontextprotocol/LICENSE -Destination $taskStage/proxy/LICENSE.modelcontextprotocol
    Copy-Item -LiteralPath docs/MCP.md -Destination $taskStage/proxy/MCP.md
    foreach ($taskDistribution in @('sdk', 'proxy')) {
        Copy-Item -LiteralPath docs/BROWSER.md -Destination "$taskStage/$taskDistribution/BROWSER.md"
        Copy-Item -LiteralPath docs/OAUTH.md -Destination "$taskStage/$taskDistribution/OAUTH.md"
        Copy-Item -LiteralPath third_party/openai-oauth/LICENSE -Destination "$taskStage/$taskDistribution/LICENSE.openai-oauth"
        Copy-Item -LiteralPath third_party/openai-oauth/NOTICE -Destination "$taskStage/$taskDistribution/NOTICE.openai-oauth"
        Copy-Item -LiteralPath third_party/openai-oauth/ADAPTATIONS.md -Destination "$taskStage/$taskDistribution/OPENAI-OAUTH-ADAPTATIONS.md"
    }
    New-Item -ItemType Directory -Path $taskStage/release -Force | Out-Null
    foreach ($taskPackage in @('ChatGPTWebSdk', 'ChatGPTWebSdk.OpenAI', 'ChatGPTWebSdk.Native')) {
        Copy-Item -LiteralPath "$taskStage/packages/$taskPackage.$taskVersion.nupkg" -Destination $taskStage/release
    }
    foreach ($taskExtension in @("chatgpt-web-sdk-auth-chromium-$taskVersion.zip", "chatgpt-web-sdk-auth-firefox-$taskVersion.zip", "chatgpt-web-sdk-auth-firefox-$taskVersion.xpi")) {
        Copy-Item -LiteralPath "artifacts/extensions/$taskExtension" -Destination $taskStage/release
    }
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    foreach ($taskArchive in @(@('sdk', "ChatGPTWebSdk-DLLs-$taskVersion.zip"), @('proxy', "ChatGPTWebSdk-Proxy-$taskVersion.zip"))) {
        $taskZipPath = Join-Path $taskStage ('release/' + $taskArchive[1])
        if (Test-Path -LiteralPath $taskZipPath) { Remove-Item -LiteralPath $taskZipPath }
        [IO.Compression.ZipFile]::CreateFromDirectory((Join-Path $taskStage $taskArchive[0]), $taskZipPath)
    }
    $taskChecksumLines = Get-ChildItem -LiteralPath $taskStage/release -File |
        Where-Object { $_.Extension -in @('.nupkg', '.zip', '.xpi', '.gz') -and $_.Name.Contains($taskVersion) } |
        Sort-Object Name | ForEach-Object { (Get-FileHash -LiteralPath $_.FullName -Algorithm SHA256).Hash.ToLowerInvariant() + '  ' + $_.Name }
    [IO.File]::WriteAllLines((Join-Path $taskStage 'release/SHA256SUMS.txt'), [string[]]$taskChecksumLines)
    & ./tools/Test-Distribution.ps1 -Stage $taskStage -Version $taskVersion
    if (Test-Path -LiteralPath $taskDist) {
        $taskPrevious = Join-Path $PSScriptRoot ("artifacts/dist/previous-" + [guid]::NewGuid().ToString('N'))
        Move-Item -LiteralPath $taskDist -Destination $taskPrevious
    }
    Move-Item -LiteralPath $taskStage -Destination $taskDist
    Write-Host "Release $taskVersion verified in $taskDist/release."
}
finally {
    Pop-Location
}

