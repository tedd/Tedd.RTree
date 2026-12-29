param([ValidateSet('setup','build','measure')][string]$Action)
$ErrorActionPreference='Stop'
$r='D:\Workspaces\AI\rtree-concurrency-scaling'
$repository=[IO.Path]::GetFullPath("$PSScriptRoot\..\..")
$mutex=[Threading.Mutex]::new($false,'Global\Tedd.DotNetLab.Measurement.v1');$held=$false
try {
    try {$held=$mutex.WaitOne(1800000)} catch [Threading.AbandonedMutexException] {$held=$true}
    if(-not $held){throw 'DotNetLab measurement lock busy'}
    New-Item -ItemType Directory -Path $r -Force | Out-Null
    $env:TEMP=$r;$env:TMP=$r
    $env:MSBUILDDISABLENODEREUSE='1'
    switch($Action) {
        'setup' {
            if(Test-Path -LiteralPath "$r\baseline-source"){Remove-Item -LiteralPath "$r\baseline-source" -Recurse -Force}
            & git -C $repository archive --format=zip "--output=$r\baseline.zip" 433228a src/Tedd.RTree
            if($LASTEXITCODE -ne 0){throw 'Baseline archive failed'}
            Expand-Archive -LiteralPath "$r\baseline.zip" -DestinationPath "$r\baseline-source" -Force
        }
        'build' {
            & dotnet build "$r\baseline-source\src\Tedd.RTree\Tedd.RTree.csproj" -t:Rebuild -c Release --artifacts-path "$r\baseline-lib-art" -o "$r\baseline-lib" -p:UseSharedCompilation=false
            if($LASTEXITCODE -ne 0){throw 'Baseline library build failed'}
            & dotnet build "$repository\src\Tedd.RTree\Tedd.RTree.csproj" -t:Rebuild -c Release --artifacts-path "$r\candidate-lib-art" -o "$r\candidate-lib" -p:UseSharedCompilation=false
            if($LASTEXITCODE -ne 0){throw 'Candidate library build failed'}
            & dotnet build "$PSScriptRoot\Bench.csproj" -t:Rebuild -c Release --artifacts-path "$r\caller-art" -o "$r\caller" -p:UseSharedCompilation=false "-p:LibraryPath=$r\baseline-lib\Tedd.RTree.dll"
            if($LASTEXITCODE -ne 0){throw 'Caller build failed'}
            foreach($stage in @('baseline','candidate')) {
                if(Test-Path -LiteralPath "$r\$stage-worker"){Remove-Item -LiteralPath "$r\$stage-worker" -Recurse -Force}
                New-Item -ItemType Directory -Path "$r\$stage-worker" -Force | Out-Null
                Get-ChildItem -LiteralPath "$r\caller" -File | Where-Object {$_.Name -notlike 'Tedd.RTree.*'} | Copy-Item -Destination "$r\$stage-worker"
                Copy-Item -LiteralPath "$r\$stage-lib\Tedd.RTree.dll" -Destination "$r\$stage-worker\Tedd.RTree.dll"
            }
        }
        'measure' {
            & C:\Python314\python.exe "$PSScriptRoot\run.py" $r "$repository\benchmarks\results\concurrency-scaling"
            if($LASTEXITCODE -ne 0){throw 'Measure failed'}
        }
    }
} finally {if($held){$mutex.ReleaseMutex()};$mutex.Dispose()}
