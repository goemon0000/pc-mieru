function Assert-NoGcHeapHardLimit([string[]]$Names) {
    foreach ($name in $Names) {
        if ($name -match '^(?:DOTNET|COMPlus)_GCHeapHardLimit') {
            throw "A GC heap hard limit is inherited from $name"
        }
    }
}

function Assert-NoInheritedGcHeapHardLimit {
    $heapLimitPaths = 'DOTNET', 'COMPlus' | ForEach-Object { 'Env:{0}_GCHeapHardLimit*' -f $_ }
    Assert-NoGcHeapHardLimit -Names @(Get-Item $heapLimitPaths | Select-Object -ExpandProperty Name)
}
