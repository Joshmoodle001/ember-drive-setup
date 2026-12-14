param([Parameter(Mandatory=$true)][string]$ReferencePath)
$ErrorActionPreference='Stop'
$null=[Reflection.Assembly]::LoadFrom((Join-Path $PSHOME Microsoft.CodeAnalysis.dll))
$null=[Reflection.Assembly]::LoadFrom((Join-Path $PSHOME Microsoft.CodeAnalysis.CSharp.dll))
$src=Join-Path $PSScriptRoot DriveSetup.cs
$ps=(Resolve-Path (Join-Path $PSScriptRoot Engine.ps1)).Path
$dest=Join-Path $PSScriptRoot DriveSetup.exe
$refs=[Collections.Generic.List[Microsoft.CodeAnalysis.MetadataReference]]::new()
foreach($dll in @('mscorlib.dll','System.dll','System.Core.dll','System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll')) {
    $refs.Add([Microsoft.CodeAnalysis.MetadataReference]::CreateFromFile((Join-Path $ReferencePath $dll)))
}
$trees=[Collections.Generic.List[Microsoft.CodeAnalysis.SyntaxTree]]::new()
$trees.Add([Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree]::ParseText([IO.File]::ReadAllText($src)))
$opt=[Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions]::new([Microsoft.CodeAnalysis.OutputKind]::WindowsApplication)
$opt=$opt.WithPlatform([Microsoft.CodeAnalysis.Platform]::X64).WithOptimizationLevel([Microsoft.CodeAnalysis.OptimizationLevel]::Release).WithDeterministic($true)
$c=[Microsoft.CodeAnalysis.CSharp.CSharpCompilation]::Create('DriveSetup',$trees,$refs,$opt)
$rc=[Collections.Generic.List[Microsoft.CodeAnalysis.ResourceDescription]]::new()
$open={ [IO.File]::OpenRead($ps) }.GetNewClosure()
$rc.Add([Microsoft.CodeAnalysis.ResourceDescription]::new('DriveSetup.Engine.ps1',[Func[IO.Stream]]$open,$true))
$m=[IO.File]::OpenRead((Join-Path $PSScriptRoot app.manifest))
$icon=[IO.File]::OpenRead((Join-Path $PSScriptRoot DriveSetup.ico))
$f=[IO.File]::Create($dest)
try {
    $win32=$c.CreateDefaultWin32Resources($true,$false,$m,$icon)
    try {
        $res=$c.Emit($f, [IO.Stream]$null,[IO.Stream]$null, $win32,$rc,[Microsoft.CodeAnalysis.Emit.EmitOptions]$null,[Threading.CancellationToken]::None)
        foreach ($d in $res.Diagnostics) { if ($d.Severity -ne 'Hidden') { Write-Host $d.ToString() } }
        if (-not $res.Success) { throw 'Compilation failed.' }
    } finally { $win32.Dispose() }
} finally { $f.Dispose(); $m.Dispose(); $icon.Dispose() }
Get-Item $dest | Select-Object Name,Length

