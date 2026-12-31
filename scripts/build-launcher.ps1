param([Parameter(Mandatory)][string]$OutputDirectory)
$ErrorActionPreference = 'Stop'
if ($env:ASANIZE_BUILD_VERSION -and [Console]::IsOutputRedirected) {
    [Console]::OutputEncoding = [Text.UTF8Encoding]::new($false)
}
$root = Split-Path $PSScriptRoot -Parent
$output = [IO.Path]::GetFullPath($OutputDirectory)
$env:TEMP = $env:TMP = $output
$icon = Join-Path $root 'assets/asanize.ico'
if (!(Test-Path -LiteralPath $icon)) { & (Join-Path $PSScriptRoot 'build-icons.ps1') }

# Keep the distribution EXE independent of the versioned host, SDK and private settings.
$sources = @(
    (Join-Path $root 'asanize/launcher/Program.cs')
    (Join-Path $root 'asanize/native/OpeningAnimation.cs')
    (Join-Path $root 'asanize/native/SystemTheme.cs')
    (Join-Path $root 'asanize/native/ReleaseFiles.cs')
    (Join-Path $output 'Version.cs')
)
$options = @('/target:winexe', '/platform:x64', '/optimize+', '/main:LaunchProgram')
$options += ('/win32icon:"{0}"' -f $icon)
$options += ('/resource:"{0}",app.ico' -f $icon)
$options += ('/resource:"{0}",release.txt' -f (Join-Path $output 'release.txt'))
$parameters = New-Object System.CodeDom.Compiler.CompilerParameters
$parameters.CompilerOptions = $options -join ' '
$parameters.GenerateExecutable = $true
# Use a distinct assembly identity when loading the Asanize UI host in-process.
$parameters.OutputAssembly = Join-Path $output 'AsanizeLauncher.exe'
$parameters.ReferencedAssemblies.AddRange([string[]]@('System.dll', 'System.Core.dll', 'System.Drawing.dll', 'System.Windows.Forms.dll'))
$parameters.TempFiles = New-Object System.CodeDom.Compiler.TempFileCollection($output, $false)
$compiler = New-Object Microsoft.CSharp.CSharpCodeProvider
try {
    $result = $compiler.CompileAssemblyFromFile($parameters, [string[]]$sources)
    if ($result.Errors.HasErrors -or $result.NativeCompilerReturnValue -ne 0) {
        throw ($result.Output -join [Environment]::NewLine)
    }
    foreach ($diagnostic in $result.Errors) {
        if ($diagnostic.IsWarning) { Write-Output ("WARNING: " + $diagnostic) }
    }
} finally {
    $compiler.Dispose()
    $parameters.TempFiles.Dispose()
}
