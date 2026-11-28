# Devolve a barra de tarefas do Windows escondida pelo Cyl Win.
# Emergência: clique com o botão direito > Executar com o PowerShell (ou: powershell -File restaurar-barra-windows.ps1).
param([switch]$Vigia)
if ($Vigia) {
    # chamado pelo vigia: dá tempo para uma versão nova (atualização) abrir; se abriu, ela cuida da barra
    Start-Sleep -Seconds 6
    if (Get-Process CylWin -ErrorAction SilentlyContinue) { exit }
}
Add-Type -Namespace CylWin -Name Bar -MemberDefinition @'
[StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }
[DllImport("user32.dll")] public static extern IntPtr FindWindow(string c, string w);
[DllImport("user32.dll")] public static extern IntPtr FindWindowEx(IntPtr p, IntPtr a, string c, string w);
[DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
[DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
[DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
[DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
[DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint a, uint p, ref RECT r, uint f);
'@
$main = [CylWin.Bar]::FindWindow('Shell_TrayWnd', $null)
if ($main -eq [IntPtr]::Zero) { Start-Process explorer.exe; exit }
if ([CylWin.Bar]::IsWindowVisible($main) -and $Vigia) { exit }
[CylWin.Bar]::ShowWindow($main, 5) | Out-Null
$h = [IntPtr]::Zero
while (($h = [CylWin.Bar]::FindWindowEx([IntPtr]::Zero, $h, 'Shell_SecondaryTrayWnd', $null)) -ne [IntPtr]::Zero) {
    [CylWin.Bar]::ShowWindow($h, 5) | Out-Null
}
# área de trabalho: a tela menos a barra (barra embaixo, que é o padrão)
$s = New-Object CylWin.Bar+RECT
$s.Right = [CylWin.Bar]::GetSystemMetrics(0); $s.Bottom = [CylWin.Bar]::GetSystemMetrics(1)
$t = New-Object CylWin.Bar+RECT
if ([CylWin.Bar]::GetWindowRect($main, [ref]$t) -and $t.Top -gt 0 -and $t.Bottom -ge $s.Bottom) { $s.Bottom = $t.Top }
[CylWin.Bar]::SystemParametersInfo(0x2F, 0, [ref]$s, 2) | Out-Null
Write-Host 'Barra de tarefas do Windows de volta.'
