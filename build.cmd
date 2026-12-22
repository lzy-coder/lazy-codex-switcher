@echo off
setlocal
set "compiler=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\csc.exe"
set "source=%~dp0src"
set "assets=%~dp0assets"
set "output=%~dp0dist"
set "wpf=%SystemRoot%\Microsoft.NET\Framework64\v4.0.30319\WPF"

if not exist "%compiler%" (
    echo The 64-bit .NET Framework 4.x C# compiler was not found. 1>&2
    exit /b 1
)
if not exist "%output%\." mkdir "%output%"
if errorlevel 1 exit /b 1

"%compiler%" /nologo /target:winexe /platform:anycpu /optimize+ /codepage:65001 ^
    "/win32icon:%assets%\app.ico" "/resource:%assets%\logo.png,LazyCodexSwitcher.Logo.png" ^
    /reference:System.Windows.Forms.dll /reference:System.Drawing.dll /reference:System.Web.Extensions.dll ^
    /reference:System.Xaml.dll "/reference:%wpf%\WindowsBase.dll" "/reference:%wpf%\PresentationCore.dll" "/reference:%wpf%\WindowsFormsIntegration.dll" ^
    "/reference:%wpf%\PresentationFramework.dll" "/resource:%source%\Dashboard.xaml,LazyCodexSwitcher.Dashboard.xaml" ^
    /reference:System.Management.dll /reference:System.Security.dll "/out:%output%\LazyCodexSwitcher.exe" ^
    "%source%\AccountWindow.cs" "%source%\CodexAccounts.cs" "%source%\CodexClient.cs" "%source%\NativeAccountSwitch.cs" ^
    "%source%\SubscriptionDate.cs" "%source%\TaskWindow.cs" "%source%\QuotaMonitor.cs" "%source%\LoginProtection.cs"
if errorlevel 1 exit /b 1
echo Built "%output%\LazyCodexSwitcher.exe"
