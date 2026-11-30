param([int]$BrowserPid, [string]$Target)
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
Add-Type -AssemblyName System.Speech,System.Net.Http,System.Web.Extensions,UIAutomationClient,UIAutomationTypes
$sources = (Get-ChildItem -LiteralPath (Join-Path $root 'apps/windows-voice') -Filter '*.cs' -File).FullName
$types = Add-Type -Path $sources -ReferencedAssemblies 'System','System.Core','System.Speech','System.Net.Http','System.Web.Extensions' -PassThru
$navigation = $types | Where-Object FullName -eq 'Oliver.Voice.BrowserSiteNavigation'
$method = $navigation.GetMethod('NavigateInWindow',[Reflection.BindingFlags]'Static,NonPublic')
$process = Get-Process -Id $BrowserPid -ErrorAction Stop
$watch = [Diagnostics.Stopwatch]::StartNew()
do {
    $process.Refresh()
    $window = $process.MainWindowHandle
    if ($window -ne [IntPtr]::Zero) { break }
    Start-Sleep -Milliseconds 120
} while ($watch.ElapsedMilliseconds -lt 6500)
if ($window -eq [IntPtr]::Zero) { throw 'The isolated Brave window did not start.' }
if (!$method.Invoke($null,[object[]]@($window,[Uri]$Target,'brave',[Threading.CancellationToken]::None))) {
    throw 'Same-tab browser adapter did not verify the destination.'
}
