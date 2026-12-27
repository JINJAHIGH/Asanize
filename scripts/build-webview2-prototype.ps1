param([string]$OutputDirectory = '', [string]$Python = 'python', [switch]$TransferTests, [switch]$EmbedOAuth)
$ErrorActionPreference = 'Stop'
if ($EmbedOAuth -and $TransferTests) { throw '統合試験には実際のOAuth設定を含められません。' }
$root = Split-Path $PSScriptRoot -Parent
$output = if ($OutputDirectory) { [IO.Path]::GetFullPath($OutputDirectory) } elseif ($TransferTests) { Join-Path $root 'build/transfer-tests' } else { Join-Path $root 'build/webview2-prototype' }
New-Item -ItemType Directory -Path $output -Force | Out-Null
# Keep folder settings separate from the optional release-only OAuth resource.
$configPath = Join-Path $output 'paths.public.json'
$configArgs = @('--public-config', $configPath)
if ($EmbedOAuth) { $configArgs += '--require-oauth' }
& $Python (Join-Path $root 'petal/release.py') @configArgs
if ($LASTEXITCODE -ne 0) { throw '配布用のフォルダー設定を生成できませんでした。' }
$config = Get-Content -LiteralPath $configPath -Encoding UTF8 -Raw | ConvertFrom-Json
if (@($config.PSObject.Properties).Count -ne 3) {
    throw '配布用設定にはフォルダー3項目だけを指定してください。'
}
foreach ($setting in @('sharedTemplates','userDataRoot','releaseFolder')) {
    $path = $config.$setting
    if ($path -isnot [string] -or [string]::IsNullOrWhiteSpace($path) -or $path -ne $path.Trim() -or
        $path -match '(^|[\\/])\.\.([\\/]|$)|[<>"|?*\x00-\x1f]|^([a-z]:($|[^\\/])|[\\/](?![\\/]))|^(?![a-z]:).*:|^[a-z]:.*:') {
        throw "build-config.json の $setting に有効なフォルダーを指定してください。"
    }
}
if ($config.userDataRoot -notmatch '^([a-z]:[\\/]|[\\/]{2}[^\\/]+[\\/][^\\/]+)') {
    throw 'userDataRoot はドライブ名を含む絶対パスまたは UNC パスで指定してください。'
}
& $Python (Join-Path $PSScriptRoot 'prepare_webview2.py')
if ($LASTEXITCODE -ne 0) { throw 'WebView2 SDKの準備に失敗しました' }
$sdk = Join-Path $root 'build/webview2-sdk'
$notificationPng = Join-Path $output 'app.notification-color.png'
& (Join-Path $PSScriptRoot 'build-icons.ps1') -NotificationPng $notificationPng
$exe = Join-Path $output 'Petal.exe'
if (Test-Path -LiteralPath $exe) { Remove-Item -LiteralPath $exe }
$refs = @('Microsoft.CSharp.dll','System.dll','System.Windows.Forms.dll','System.Drawing.dll','System.Core.dll','System.Web.Extensions.dll',
    'System.Runtime.dll','System.Runtime.InteropServices.WindowsRuntime.dll','System.Runtime.WindowsRuntime.dll',
    (Join-Path $env:windir 'System32/WinMetadata/Windows.Foundation.winmd'),
    (Join-Path $env:windir 'System32/WinMetadata/Windows.UI.winmd'),
    (Join-Path $env:windir 'System32/WinMetadata/Windows.Data.winmd'),
    (Join-Path $sdk 'Microsoft.Web.WebView2.Core.dll'), (Join-Path $sdk 'Microsoft.Web.WebView2.WinForms.dll'))
$refs += @('System.Web.dll','System.Net.Http.dll','System.Security.dll')
$options = @('/platform:x64', '/optimize+')
$options += ('/win32icon:"{0}"' -f (Join-Path $root 'assets/petal.ico'))
$options += ('/resource:"{0}",app.ico' -f (Join-Path $root 'assets/petal.ico'))
$options += ('/resource:"{0}",app.notification-color.png' -f $notificationPng)
$options += ('/resource:"{0}",build-config.json' -f $configPath)
if ($EmbedOAuth) {
    # Compile from the ignored input. No secret in arguments or temporary JSON.
    $options += ('/resource:"{0}",oauth-client.json' -f (Join-Path $root 'build-config.json'))
}
$options += ('/resource:"{0}",fontawesome-icons.json' -f (Join-Path $root 'assets/fontawesome-icons.json'))
$options += ('/resource:"{0}",celebrations.png' -f (Join-Path $root 'assets/celebrations.png'))
foreach ($name in @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')) {
    $options += ('/resource:"{0}",{1}' -f (Join-Path $sdk $name), $name)
}
$options += ('/resource:"{0}",tabs.html' -f (Join-Path $root 'tests/tabs.html'))
$options += ('/resource:"{0}",inbox.js' -f (Join-Path $root 'petal/native/inbox.js'))
foreach ($name in @('hub.html', 'features.js', 'effects.js', 'guards.js', 'oauth.js')) {
    $options += ('/resource:"{0}",{1}' -f (Join-Path $root "petal/native/$name"), $name)
}
foreach ($library in @('dash_prompt', 'comments')) {
    foreach ($category in (Get-ChildItem -LiteralPath (Join-Path $root "templates/$library") -Directory)) {
        foreach ($file in (Get-ChildItem -LiteralPath $category.FullName -File -Filter '*.md')) {
            $options += ('/resource:"{0}","{1}/{2}/{3}"' -f $file.FullName, $library, $category.Name, $file.Name)
        }
    }
}
$parameters = New-Object System.CodeDom.Compiler.CompilerParameters
$parameters.CompilerOptions = ($options -join ' ') + ' /target:winexe'
$parameters.GenerateExecutable = $true
$parameters.GenerateInMemory = $false
$parameters.OutputAssembly = $exe
$parameters.ReferencedAssemblies.AddRange([string[]]$refs)
$sources = @((Join-Path $root 'petal/native/WebApp.cs'), (Join-Path $root 'petal/native/NotificationBridge.cs'), (Join-Path $root 'petal/native/AppSession.cs'), (Join-Path $root 'petal/native/TabHeader.cs'))
$sources += (Join-Path $root 'petal/native/WindowsToasts.cs')
$sources += (Join-Path $root 'petal/native/ResetData.cs')
$sources += (Join-Path $root 'petal/native/WindowBar.cs')
$sources += (Join-Path $root 'petal/native/InboxReader.cs')
$sources += (Join-Path $root 'petal/native/InboxDelta.cs')
foreach ($name in @('AsanaApi.cs','ApiNotifications.cs','ApiFeed.cs','OAuthWindow.cs','OAuthHost.cs')) {
    $sources += (Join-Path $root "petal/native/$name")
}
foreach ($name in @('UiTheme.cs','SessionPages.cs','TabLayout.cs','TabMotion.cs','ModernMenu.cs','FontIcons.cs','StoragePaths.cs','LocalData.cs','Preferences.cs','DesktopSettings.cs','Features.cs','Hub.cs')) {
    $sources += (Join-Path $root "petal/native/$name")
}
if ($TransferTests) {
    foreach ($name in @('TabLayoutTests.cs','LocalDataTests.cs','FeatureTests.cs','ApiFeedTests.cs','AsanaApiTests.cs')) {
        $sources += (Join-Path $root "tests/$name")
    }
    $sources += (Join-Path $root 'tests/TransferTests.cs')
    $sources += (Join-Path $root 'tests/InboxDeltaTests.cs')
    $parameters.CompilerOptions += ' /main:TransferTests /define:TRANSFER_TESTS'
    foreach ($name in @('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll','WebView2Loader.dll')) {
        Copy-Item -LiteralPath (Join-Path $sdk $name) -Destination (Join-Path $output $name)
    }
    Copy-Item -LiteralPath (Join-Path $root 'tests/tabs.html') -Destination (Join-Path $output 'tabs.html')
    foreach ($name in @('guards.js','menu.js')) {
        Copy-Item -LiteralPath (Join-Path $root "tests/$name") -Destination (Join-Path $output $name)
    }
}
[void][Reflection.Assembly]::LoadFrom((Join-Path $sdk 'Microsoft.Web.WebView2.Core.dll'))
[void][Reflection.Assembly]::LoadFrom((Join-Path $sdk 'Microsoft.Web.WebView2.WinForms.dll'))
Add-Type -Path $sources -CompilerParameters $parameters
Copy-Item -LiteralPath (Join-Path $sdk 'LICENSE.txt') -Destination (Join-Path $output 'WebView2-LICENSE.txt')
Write-Host "WebView2試作EXEを生成しました: $exe"
