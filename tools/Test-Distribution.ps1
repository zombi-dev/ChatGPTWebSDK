param([Parameter(Mandatory)][string]$Stage, [Parameter(Mandatory)][string]$Version)
$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
Add-Type -AssemblyName System.IO.Compression.FileSystem
$release = Join-Path $Stage 'release'
$sums = Get-Content -LiteralPath "$release/SHA256SUMS.txt"
if ($sums.Count -ne 8 -or @(Get-ChildItem -LiteralPath $release -File).Count -ne 9) { throw 'Unexpected number of release assets.' }
# Match the public download table against this exact build, including the checksum file.
$readme = Get-Content -Raw -LiteralPath (Join-Path $PSScriptRoot '../README.md')
$prefix = "https://github.com/zombi-dev/ChatGPTWebSDK/releases/download/v$Version/"
foreach ($asset in (Get-ChildItem -LiteralPath $release -File)) {
    $url = [regex]::Escape($prefix + $asset.Name)
    if ($readme -cnotmatch "$url(?=[\s)]|$)") { throw "README is missing the download for $($asset.Name)." }
}
foreach ($line in $sums) {
    $digest, $name = $line -split '  ', 2
    if ([IO.Path]::GetFileName($name) -ne $name) { throw 'Unexpected asset path.' }
    $file = Join-Path $release $name
    if ((Get-FileHash -LiteralPath $file -Algorithm SHA256).Hash -ne $digest) { throw 'Release digest mismatch.' }
    $archive = [IO.Compression.ZipFile]::OpenRead($file)
    try {
        $paths = @($archive.Entries | ForEach-Object { $_.FullName })
        if (!$paths.Count -or ($paths -match '(?i)(Playwright|ChatGPTWebSdk\.Browser|\.har$|\.sessions/|\.local/|sdk-plan-registration\.json|authentication\.txt|\.env$|(^|/)\.\./)')) {
            throw "Invalid archive content in $name."
        }
        if ($name -eq "ChatGPTWebSdk-Proxy-$Version.zip" -and ($paths -match '(?i)(^|[\\/])(bin|obj|artifacts)[\\/]')) {
            throw 'The proxy archive includes stale build output.'
        }
        if ($name -like "chatgpt-web-sdk-auth-*") {
            foreach ($required in @('manifest.json','popup.html','popup.js','popup.css','pair.js','background.js','auth.js')) {
                if ($paths -cnotcontains $required -or !$archive.GetEntry($required).Length) {
                    throw "Missing extension file $required in $name."
                }
            }
            $reader = [IO.StreamReader]::new($archive.GetEntry('manifest.json').Open())
            try { $manifest = $reader.ReadToEnd() | ConvertFrom-Json }
            finally { $reader.Dispose() }
            if ($manifest.version -ne $Version -or $manifest.action.default_popup -cne 'popup.html') {
                throw "Unexpected extension popup or version in $name."
            }
        }
        if ($name -eq "ChatGPTWebSdk.$Version.nupkg" -and $paths -notcontains 'docs/BROWSER.md') {
            throw 'The core package is missing the browser guide.'
        }
        if ($name -in @("ChatGPTWebSdk-DLLs-$Version.zip", "ChatGPTWebSdk-Proxy-$Version.zip") -and $paths -notcontains 'BROWSER.md') {
            throw 'An executable distribution is missing the browser guide.'
        }
        if ($name.EndsWith('.nupkg') -and ($paths -notcontains 'README.md' -or !($paths -match '^lib/net8\.0/.*\.dll$'))) {
            throw "Incomplete NuGet package $name."
        }
    }
    finally { $archive.Dispose() }
}
$check = Join-Path $Stage 'verification'
[IO.Compression.ZipFile]::ExtractToDirectory("$release/ChatGPTWebSdk-DLLs-$Version.zip", "$check/dlls")
dotnet build "$check/dlls/QuickStart" -c Release --nologo
if ($LASTEXITCODE -ne 0) { throw 'QuickStart did not compile from the DLL archive.' }
$assemblyVersion = [Reflection.AssemblyName]::GetAssemblyName("$check/dlls/OpenAI.dll").Version
if ($assemblyVersion -ne [version]'2.14.0.0') { throw 'Unexpected replacement assembly version.' }
# Keep previously cached local builds of the same version out of the consumer check.
$feed = [Security.SecurityElement]::Escape($release)
@"
<configuration>
  <packageSources><clear/><add key="local" value="$feed"/><add key="nuget" value="https://api.nuget.org/v3/index.json"/></packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="ChatGPTWebSdk*"/></packageSource>
    <packageSource key="nuget"><package pattern="*"/></packageSource>
  </packageSourceMapping>
</configuration>
"@ | Set-Content -LiteralPath "$check/NuGet.Config"
foreach ($package in @('ChatGPTWebSdk','ChatGPTWebSdk.Native','ChatGPTWebSdk.OpenAI')) {
    $path = Join-Path $check $package
    New-Item -ItemType Directory -Path $path -Force | Out-Null
    @"
<Project Sdk="Microsoft.NET.Sdk">
  <PropertyGroup><OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework><ImplicitUsings>enable</ImplicitUsings></PropertyGroup>
  <ItemGroup><PackageReference Include="$package" Version="[$Version]" /></ItemGroup>
</Project>
"@ | Set-Content -LiteralPath "$path/Consumer.csproj"
    $client = switch ($package) {
        'ChatGPTWebSdk.Native' { '_ = ChatGPTWebSdk.Native.ChatGPTOfficial.CreateCompatibleClient("synthetic", ApiEndpoints.Gemini).GetChatClient("fixture");' }
        'ChatGPTWebSdk.OpenAI' { '_ = OpenAI.ChatGPTOfficial.CreateCompatibleClient("synthetic", ApiEndpoints.OpenRouter).GetChatClient("fixture");' }
        default { '' }
    }
    @"
using ChatGPTWebSdk.OpenAI;
$client
using var api = new ApiSession("synthetic");
using var custom = new ApiSession("synthetic", baseUri: new Uri("https://example.invalid/nested/v1"));
if (api.OpenChat("m").Protocol != ApiChatProtocol.Responses ||
    custom.OpenChat("m", userId: "demo").Protocol != ApiChatProtocol.ChatCompletions)
    throw new Exception("Unexpected API protocol.");
Func<Microsoft.Extensions.AI.IChatClient, ApiChat> provider = client => ApiChat.FromClient(client, "model");
Func<ApiChat, IAsyncEnumerable<string>> tokens = chat => chat.StreamAsync("hello");
// Compile the complete public pairing and streaming surface without user credentials or network requests.
Func<Action<string>, CancellationToken, Task<ChatGPTWebSdk.Plan.ChatGptPlan>> pair =
    (show, ct) => ChatGPTWebSdk.Plan.ChatGptPlan.SignInWithExtensionAsync("Example", "registration", show, ct);
Func<ChatGPTWebSdk.Plan.ChatGptPlan, IAsyncEnumerable<string>> stream =
    p => p.Chat("fixture", temporary: true).StreamAsync("test",
        new[] { new ChatGPTWebSdk.Plan.PlanAttachment("input.txt", new byte[] { 97 }) });
if (new ChatGPTWebSdk.Web.WebClientOptions().Mode != ChatGPTWebSdk.Web.WebExecutionMode.ApiOnly)
    throw new Exception("Unexpected default mode.");
await using var interactive = ChatGPTWebSdk.Conversations.WebSession.Interactive(
    new ChatGPTWebSdk.Browser.BrowserOptions { DriverPath = "must-not-be-started" });
if (interactive.Mode != ChatGPTWebSdk.Web.WebExecutionMode.BrowserOnly)
    throw new Exception("Unexpected interactive mode.");
Func<ChatGPTWebSdk.Plan.ChatGptPlan, ChatGPTWebSdk.Plan.PlanConversation> bound =
    plan => interactive.PlanChat(plan, "test");
var keyed = interactive.ApiChat(custom, "m", "demo", temporary: true);
await keyed.ClearAsync();
var code = ChatGPTWebSdk.Conversations.ChatCode.Parse("https://chatgpt.com/share/example");
if (code.Kind != ChatGPTWebSdk.Conversations.ChatKind.Share) throw new Exception("Unexpected code.");
"@ | Set-Content -LiteralPath "$path/Program.cs"
    dotnet restore $path --packages "$check/packages" --configfile "$check/NuGet.Config" --nologo
    if ($LASTEXITCODE -ne 0) { throw "Restore failed for $package." }
    dotnet run --project $path -c Release --no-restore
    if ($LASTEXITCODE -ne 0) { throw "Consumer failed for $package." }
}
Write-Host 'Verified eight assets, QuickStart and all three NuGet consumers.'
