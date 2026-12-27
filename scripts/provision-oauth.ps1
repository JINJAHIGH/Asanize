param(
    [string]$ConfigPath = (Join-Path (Split-Path -Parent $PSScriptRoot) 'build-config.json')
)
# 実際にアプリを起動する Windows ユーザーで実行する。値は引数やログに渡さない。
$ErrorActionPreference = 'Stop'
try {
    Add-Type -AssemblyName System.Security
    $config = Get-Content -LiteralPath $ConfigPath -Raw -Encoding UTF8 | ConvertFrom-Json
    if ($config -isnot [PSCustomObject] -or
        $config.clientId -isnot [string] -or $config.clientId -notmatch '\A[0-9]{1,64}\z' -or
        $config.clientId -match '^0+$' -or $config.clientSecret -eq 'YOUR_ASANA_CLIENT_SECRET' -or
        $config.clientSecret -isnot [string] -or $config.clientSecret -notmatch '\A[!-~]{1,1024}\z') {
        throw 'Invalid configuration'
    }
    $json = @{clientId=$config.clientId; clientSecret=$config.clientSecret} | ConvertTo-Json -Compress
    $plain = [Text.Encoding]::UTF8.GetBytes($json)
    try {
        $protected = [Security.Cryptography.ProtectedData]::Protect(
            $plain, $null, [Security.Cryptography.DataProtectionScope]::CurrentUser)
    } finally {
        [Array]::Clear($plain, 0, $plain.Length)
    }

    $directory = Join-Path $env:LOCALAPPDATA 'Asana-WA\OAuth'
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
    # JSON解析エラーには入力内容が含まれうるため、例外の詳細も出力しない。
    throw 'OAuth設定を登録できませんでした。設定ファイルのclientIdとclientSecret、保存先の権限を確認してください。'
}
Write-Host '現在のWindowsユーザーにOAuth設定を登録しました。'
