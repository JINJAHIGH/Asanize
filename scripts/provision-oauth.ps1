param(
    [string]$ConfigPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'asanize_config.py')
)
# 実際にアプリを起動する Windows ユーザーで実行する。値は引数やログに渡さない。
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Security
    # ビルドと同じ読み取り処理で検証したOAuthの2項目だけを受け取る。
    $reader = Join-Path (Split-Path -Parent $PSScriptRoot) 'asanize/release.py'
    $json = & python $reader --oauth-pipe $ConfigPath 2>$null
    if ($LASTEXITCODE -ne 0 -or $json -isnot [string] -or !$json) {
        throw 'Invalid configuration'
    }
    $plain = [Text.Encoding]::UTF8.GetBytes($json)
    try {
        $protected = [Security.Cryptography.ProtectedData]::Protect(
            $plain, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    } finally {
        [Array]::Clear($plain, 0, $plain.Length)
    }

    $directory = Join-Path $env:LOCALAPPDATA 'Asanize\OAuth'
    [void][IO.Directory]::CreateDirectory($directory)
    $target = Join-Path $directory 'client.bin'
    $temp = Join-Path $directory ([IO.Path]::GetRandomFileName())
    try {
        [IO.File]::WriteAllBytes($temp, $protected)
        if ([IO.File]::Exists($target)) {
            [IO.File]::Replace($temp, $target, [NullString]::Value)
        } else {
            [IO.File]::Move($temp, $target)
        }
    } finally {
        [IO.File]::Delete($temp)
    }
} catch {
    # 設定の解析エラーには入力内容が含まれうるため、例外の詳細も出力しない。
    throw 'OAuth設定を登録できませんでした。Python、asanize_config.pyのclientIdとclientSecret、保存先の権限を確認してください。'
}
Write-Host '現在のWindowsユーザーにOAuth設定を登録しました。'
