<#
Logs Kite.App's memory every few seconds with the window state, to find what makes it grow.
Read-only: it never touches the app. Start it before or after Kite; it waits for the process
and keeps going across restarts. Stop with Ctrl+C.

  powershell -ExecutionPolicy Bypass -File scripts\dev\memlog.ps1 [-Name Kite.App] [-Seconds 5] [-Dir <folder>]

Writes <Dir>\memlog-<start time>.csv (default Documents\kite-memlog). Match rows against
"video hidden" / "video shown" in %APPDATA%\io.github.drhatl95.kite\logs\kite-engine.*.log (UTC).
Not logged: a monitor that is asleep. `locked` covers the lock screen only.
#>
param([string]$Name = 'Kite.App', [int]$Seconds = 5, [string]$Dir = (Join-Path ([Environment]::GetFolderPath('MyDocuments')) 'kite-memlog'))

Add-Type @"
using System; using System.Runtime.InteropServices;
public static class KiteMemlog {
  [StructLayout(LayoutKind.Sequential)] public struct PT { public int x, y; }
  [StructLayout(LayoutKind.Sequential)] public struct R { public int l, t, r, b; }
  [DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
  [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
  [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out R r);
  [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
  [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
  [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
  [DllImport("kernel32.dll")] public static extern IntPtr OpenThread(int access, bool inherit, int id);
  [DllImport("kernel32.dll")] public static extern bool CloseHandle(IntPtr h);
  [DllImport("kernel32.dll")] public static extern int GetThreadDescription(IntPtr h, out IntPtr desc);
  public static string ThreadName(int id) {
    IntPtr h = OpenThread(0x0800, false, id); if (h == IntPtr.Zero) return "";
    IntPtr p; GetThreadDescription(h, out p); CloseHandle(h);
    return p == IntPtr.Zero ? "" : Marshal.PtrToStringUni(p);
  }
}
"@

New-Item -ItemType Directory -Force $Dir | Out-Null
$file = Join-Path $Dir ("memlog-{0:yyyy-MM-dd_HHmmss}.csv" -f (Get-Date))
'time,pid,privateMB,workingSetMB,gpuMB,handles,threads,cpuPct,renderCpuPct,window,width,height,x,y,foreground,cursorOver,locked' | Set-Content $file
"Logging to $file every $Seconds s. Ctrl+C to stop."

$last = $null   # pid, wall clock, process CPU ms, render thread id and its CPU ms
while ($true) {
  Start-Sleep -Seconds $Seconds
  $p = Get-Process $Name -ErrorAction SilentlyContinue | Select-Object -First 1
  if (-not $p) { $last = $null; continue }
  $now = Get-Date
  if (-not $last -or $last.Pid -ne $p.Id) {
    $render = $p.Threads | Where-Object { [KiteMemlog]::ThreadName($_.Id) -eq 'DwmRenderTimerLoop' } | Select-Object -First 1
    $last = @{ Pid = $p.Id; At = $now; Cpu = $p.TotalProcessorTime.TotalMilliseconds; RenderId = $render.Id; RenderCpu = 0.0 }
    if ($render) { $last.RenderCpu = $render.TotalProcessorTime.TotalMilliseconds }
    continue   # the first sample of a process is only the baseline for the CPU columns
  }
  $wall = ($now - $last.At).TotalMilliseconds
  $cpu = $p.TotalProcessorTime.TotalMilliseconds
  $render = $p.Threads | Where-Object Id -eq $last.RenderId
  $renderCpu = if ($render) { $render.TotalProcessorTime.TotalMilliseconds } else { $last.RenderCpu }

  $gpu = Get-Counter "\GPU Process Memory(pid_$($p.Id)_*)\Dedicated Usage" -ErrorAction SilentlyContinue
  $gpuMB = if ($gpu) { [int](($gpu.CounterSamples | Measure-Object CookedValue -Sum).Sum / 1MB) } else { '' }

  $h = $p.MainWindowHandle
  $r = New-Object KiteMemlog+R; $pt = New-Object KiteMemlog+PT; $fg = [uint32]0
  [void][KiteMemlog]::GetWindowRect($h, [ref]$r); [void][KiteMemlog]::GetCursorPos([ref]$pt)
  [void][KiteMemlog]::GetWindowThreadProcessId([KiteMemlog]::GetForegroundWindow(), [ref]$fg)
  $window = if ($h -eq [IntPtr]::Zero -or -not [KiteMemlog]::IsWindowVisible($h)) { 'hidden' } elseif ([KiteMemlog]::IsIconic($h)) { 'minimized' } else { 'shown' }
  $over = $window -eq 'shown' -and $pt.x -ge $r.l -and $pt.x -lt $r.r -and $pt.y -ge $r.t -and $pt.y -lt $r.b
  $locked = [bool](Get-Process LogonUI -ErrorAction SilentlyContinue)

  ('{0:yyyy-MM-ddTHH:mm:ss},{1},{2},{3},{4},{5},{6},{7:F0},{8:F0},{9},{10},{11},{12},{13},{14},{15},{16}' -f $now, $p.Id,
    [int]($p.PrivateMemorySize64 / 1MB), [int]($p.WorkingSet64 / 1MB), $gpuMB, $p.HandleCount, $p.Threads.Count,
    (100 * ($cpu - $last.Cpu) / $wall), (100 * ($renderCpu - $last.RenderCpu) / $wall),
    $window, ($r.r - $r.l), ($r.b - $r.t), $r.l, $r.t, ($fg -eq $p.Id), $over, $locked) | Add-Content $file
  $last.At = $now; $last.Cpu = $cpu; $last.RenderCpu = $renderCpu
}
