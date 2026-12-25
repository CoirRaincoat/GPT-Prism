function Get-PrismInstall {
    $packages = @(Get-AppxPackage -Name OpenAI.Codex)
    if ($packages.Count -ne 1 -or $packages[0].PackageFamilyName -cne 'OpenAI.Codex_2p2nqsd0c76g0' -or
        "$($packages[0].Status)" -ne 'Ok') { throw 'No unique healthy Store registration.' }
    $package = $packages[0]
    $manifest = Get-AppxPackageManifest -Package $package
    $apps = @($manifest.Package.Applications.Application | Where-Object {
        "$($_.Executable)".Replace('/','\') -ieq 'app\ChatGPT.exe'
    })
    # Only the known full-trust primary App and (optionally) its exact Skydive sibling.
    $main = @($apps | Where-Object { $_.Id -ceq 'App' })
    $other = @($apps | Where-Object { $_.Id -ceq 'Skydive' })
    if ($main.Count -ne 1 -or $apps.Count -ne 1 + $other.Count -or $other.Count -gt 1 -or
        $main[0].EntryPoint -cne 'Windows.FullTrustApplication' -or
        @($main[0].Attributes | Where-Object LocalName -eq 'Parameters').Count -ne 0) { throw 'Ambiguous primary entry.' }
    if ($other.Count) {
        $argsAttr = @($other[0].Attributes | Where-Object LocalName -eq 'Parameters')
        if ($other[0].EntryPoint -cne 'Windows.FullTrustApplication' -or $argsAttr.Count -ne 1 -or
            $argsAttr[0].Value -cne '--open-skydive') { throw 'Unknown secondary entry.' }
    }
    $install = ConvertTo-DreamSkinCodexInstall -Package $package -Manifest @{
        Package = @{ Applications = @{ Application = $main } }
    }
    if (!$install -or $install.AppUserModelId -cne 'OpenAI.Codex_2p2nqsd0c76g0!App') { throw 'Unverified Store package.' }
    return $install
}
