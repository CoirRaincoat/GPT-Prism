function Get-PrismInstall {
    # Glass requires one registration even during a Store update. Use the
    # wallpaper launcher's validator on the complete, unfiltered manifest.
    $packages = @(Get-AppxPackage -Name OpenAI.Codex -ErrorAction Stop)
    if ($packages.Count -ne 1) { throw 'No unique Store registration.' }
    $install = ConvertTo-DreamSkinCodexInstall -Package $packages[0]
    if (!$install -or $install.AppUserModelId -cne 'OpenAI.Codex_2p2nqsd0c76g0!App') { throw 'Unverified Store package.' }
    return $install
}
