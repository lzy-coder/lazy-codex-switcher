# Run from the repository root in an interactive Windows session.
# Use isolated source copies and a local mock CLI for this test build only.
$ErrorActionPreference = 'Stop'
if (!(Test-Path -LiteralPath 'tests\TestTray.cs')) { throw 'Run this test from the project root.' }
$root = Join-Path ([System.IO.Path]::GetTempPath()) ('lazy-v02-check-' + [guid]::NewGuid().ToString('N'))
[void](New-Item -ItemType Directory -Path $root)
$env:SWITCHER_REVIEW_FIXTURE = $root
$accountsCopy = Join-Path $root 'CodexAccounts.cs'
$nativeCopy = Join-Path $root 'NativeAccountSwitch.cs'
$utf8 = New-Object Text.UTF8Encoding($false)
$source = Get-Content -Raw -Encoding UTF8 src/CodexAccounts.cs
$accounts = $source.Replace('Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "CodexAccountSwitcher"', 'Environment.GetEnvironmentVariable("SWITCHER_REVIEW_FIXTURE"), "test-slots"')
$switch = Get-Content -Raw -Encoding UTF8 src/NativeAccountSwitch.cs
$native = $switch.Replace('MainHome = ResolveMainHome();','MainHome = Path.Combine(Environment.GetEnvironmentVariable("SWITCHER_REVIEW_FIXTURE"), "test-desktop");').Replace('Local\CodexAccountSwitcher.NativeLogin', ('Local\SwitcherTest-' + [guid]::NewGuid().ToString('N')))
if ($accounts -eq $source -or $native.Contains('MainHome = ResolveMainHome();') -or !$native.Contains('"test-desktop"') -or $native.Contains('CodexAccountSwitcher.NativeLogin')) { throw 'Fixture not isolated' }
[IO.File]::WriteAllText($accountsCopy, $accounts, $utf8)
[IO.File]::WriteAllText($nativeCopy, $native, $utf8)
Write-Output $root
$clientCopy = Join-Path $root 'CodexClient.cs'
$client = Get-Content -Raw -Encoding UTF8 src/CodexClient.cs
$mock = $client.Replace('FileName = FindCli(),','FileName = System.Reflection.Assembly.GetExecutingAssembly().Location,')
if($mock -eq $client) { throw 'Mock CLI injection failed' }
[IO.File]::WriteAllText($clientCopy, $mock, $utf8)
$fixture = 'tests\TestTray.cs'
$tester = Join-Path $root 'TestTray.exe'
$csc = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$wpf = Join-Path (Split-Path -Parent $csc) 'WPF'
& $csc /nologo /target:exe /main:TestTray /codepage:65001 /r:System.Windows.Forms.dll /r:System.Drawing.dll /r:System.Web.Extensions.dll /r:System.Management.dll /r:System.Security.dll /r:System.Xaml.dll "/r:$wpf\WindowsBase.dll" "/r:$wpf\PresentationCore.dll" "/r:$wpf\PresentationFramework.dll" "/r:$wpf\WindowsFormsIntegration.dll" "/resource:src\Dashboard.xaml,LazyCodexSwitcher.Dashboard.xaml" "/resource:assets\logo.png,LazyCodexSwitcher.Logo.png" "/win32icon:assets\app.ico" "/out:$tester" $fixture $accountsCopy $nativeCopy src\LoginProtection.cs src\QuotaMonitor.cs src\AccountWindow.cs $clientCopy src\SubscriptionDate.cs src\TaskWindow.cs
if ($LASTEXITCODE -ne 0) { exit 1 }
& $tester
exit $LASTEXITCODE
