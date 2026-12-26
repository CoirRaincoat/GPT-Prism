# Only synthetic Store metadata. Do not query Appx, launch an executable, or read user state.
$ErrorActionPreference = 'Stop'
$scripts = Join-Path $PSScriptRoot '..\scripts'
. (Join-Path $scripts 'common-windows.ps1')
. (Join-Path $scripts 'glass-install.ps1')

$registered = [pscustomobject]@{
  Name = 'OpenAI.Codex'
  PackageFullName = 'OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0'
  PackageFamilyName = 'OpenAI.Codex_2p2nqsd0c76g0'
  InstallLocation = 'C:\Fixture Store\OpenAI.Codex_1.2.3.4_x64__2p2nqsd0c76g0'
  SignatureKind = 'Store'
  IsDevelopmentMode = $false
  Status = 'Ok'
  Version = [version]'1.2.3.4'
}
$registrations = @($registered)
$expectedExe = Join-Path $registered.InstallLocation 'app\ChatGPT.exe'
$present = $true
function Test-Path {
  param($LiteralPath, $PathType)
  return $script:present -and $LiteralPath -ceq $script:expectedExe -and $PathType -ceq 'Leaf'
}
function Get-AppxPackage {
  param($Name)
  if ($Name -cne 'OpenAI.Codex') { throw 'Unexpected package lookup.' }
  return $script:registrations
}
function Get-AppxPackageManifest {
  param($Package)
  if ($Package -ne $script:registered) { throw 'Unexpected manifest lookup.' }
  return $script:fixtureManifest
}

$app = '<Application Id="App" Executable="app/ChatGPT.exe" EntryPoint="Windows.FullTrustApplication" />'
$skydive = '<Application Id="Skydive" Executable="app\ChatGPT.exe" EntryPoint="Windows.FullTrustApplication" uap10:Parameters="--open-skydive" />'
$other = '<Application Id="Other" Executable="other\Other.exe" />'
function Assert-StoreEntries([string]$Case, [string]$Entries, [switch]$Valid) {
  $script:fixtureManifest = [xml](
    '<Package xmlns="http://schemas.microsoft.com/appx/manifest/foundation/windows10" ' +
    'xmlns:uap10="http://schemas.microsoft.com/appx/manifest/uap/windows10/10">' +
    "<Applications>$Entries</Applications></Package>")
  $installs = @(Get-DreamSkinRegisteredCodexInstalls)
  $glassRefused = $false
  try { $glass = Get-PrismInstall } catch { if ($Valid) { throw }; $glassRefused = $true }
  if (!$Valid) {
    if ($installs.Count -or !$glassRefused) { throw "Accepted invalid Store identity for $Case." }
    return
  }
  if ($installs.Count -ne 1) { throw "Missing unique wallpaper installation for $Case." }
  foreach ($install in $installs[0], (Get-DreamSkinCodexInstall), $glass) {
    if ($install.Executable -cne $script:expectedExe -or $install.ApplicationId -cne 'App' -or
        $install.AppUserModelId -cne 'OpenAI.Codex_2p2nqsd0c76g0!App') {
      throw "Wrong primary identity for $Case."
    }
    Assert-DreamSkinCodexDirectLaunchTarget -Codex $install
  }
}

Assert-StoreEntries 'single application' $app -Valid
Assert-StoreEntries 'unrelated helper' ($other + $app) -Valid
Assert-StoreEntries 'both entries' ($app + $skydive) -Valid
Assert-StoreEntries 'Skydive first' ($skydive + $other + $app) -Valid
$saved = @{
  codexExe = $expectedExe; codexPackageRoot = $registered.InstallLocation
  codexPackageFullName = $registered.PackageFullName; codexPackageFamilyName = $registered.PackageFamilyName
}
$restored = Get-DreamSkinCodexInstallFromState -State $saved
if (!$restored.RegisteredPackageVerified -or $restored.ApplicationId -cne 'App') {
  throw 'Dual-entry package state did not resolve to the primary application.'
}

Assert-StoreEntries 'no application' ''
Assert-StoreEntries 'Skydive alone' $skydive
Assert-StoreEntries 'unknown primary' $app.Replace('Id="App"', 'Id="Unknown"')
Assert-StoreEntries 'incorrect case' $app.Replace('Id="App"', 'Id="app"')
Assert-StoreEntries 'hidden character in Id' $app.Replace('Id="App"', 'Id="A&#173;pp"')
Assert-StoreEntries 'unknown sibling' ($app + $skydive.Replace('Skydive', 'Unknown'))
Assert-StoreEntries 'third identity' ($app + $skydive + $other.Replace('other\Other.exe', 'app\CHATGPT.EXE'))
Assert-StoreEntries 'aliased same-executable path' ($app + $other.Replace('other\Other.exe', 'app\.\ChatGPT.exe'))
Assert-StoreEntries 'duplicate primary' ($app + $app)
Assert-StoreEntries 'duplicate secondary' ($app + $skydive + $skydive)
Assert-StoreEntries 'reused primary Id on different executable' ($app + $other.Replace('Other"', 'App"'))
Assert-StoreEntries 'wrong sibling path' ($app + $skydive.Replace('app\', 'other\'))
Assert-StoreEntries 'wrong primary path' $app.Replace('app/', '../app/')
Assert-StoreEntries 'missing entry point' $app.Replace(' EntryPoint="Windows.FullTrustApplication"', '')
Assert-StoreEntries 'wrong primary trust' $app.Replace('FullTrustApplication', 'Other')
Assert-StoreEntries 'wrong sibling trust' ($app + $skydive.Replace('FullTrustApplication', 'Other'))
Assert-StoreEntries 'empty parameter on primary' $app.Replace('/>', 'Parameters="" />')
Assert-StoreEntries 'namespaced parameter on primary' ($app.Replace('/>', 'uap10:Parameters="--other" />') + $skydive)
Assert-StoreEntries 'missing secondary parameter' ($app + $skydive.Replace(' uap10:Parameters="--open-skydive"', ''))
Assert-StoreEntries 'extra secondary argument' ($app + $skydive.Replace('--open-skydive', '--open-skydive --other'))
Assert-StoreEntries 'hidden character in secondary argument' ($app + $skydive.Replace('--open-skydive', '--open-&#173;skydive'))
Assert-StoreEntries 'duplicate secondary parameter' ($app + $skydive.Replace('/>', 'Parameters="--open-skydive" />'))
if (Get-DreamSkinCodexInstallFromState -State $saved) { throw 'Stored paths bypassed a rejected manifest.' }

foreach ($change in @(
  @{Key = 'PackageFamilyName'; Value = 'OpenAI.Codex_wrong'},
  @{Key = 'Status'; Value = 'Modified'},
  @{Key = 'SignatureKind'; Value = 'Developer'},
  @{Key = 'IsDevelopmentMode'; Value = $true}
)) {
  $old = $registered.($change.Key)
  $registered.($change.Key) = $change.Value
  Assert-StoreEntries $change.Key ($app + $skydive)
  $registered.($change.Key) = $old
}
$present = $false
Assert-StoreEntries 'missing executable' ($app + $skydive)
$present = $true
$registrations = @($registered, $registered)
$refused = $false
try { $null = Get-PrismInstall } catch { $refused = $true }
if (!$refused) { throw 'Glass accepted multiple Store registrations.' }
Write-Output 'Store installation identity tests passed.'
