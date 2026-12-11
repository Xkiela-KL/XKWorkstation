using System.Runtime.InteropServices;

namespace XKStandby;

internal static class Win32 {
	[StructLayout(LayoutKind.Sequential)]
	private struct LASTINPUTINFO {
		public uint cbSize;
		public uint dwTime;
	}

	[DllImport("user32.dll")]
	private static extern bool GetLastInputInfo(ref LASTINPUTINFO plii);

	[DllImport("user32.dll")]
	private static extern int GetSystemMetrics(int nIndex);

	[DllImport("kernel32.dll")]
	private static extern bool GetSystemTimes(out long idle, out long kernel, out long user);

	[DllImport("powrprof.dll", SetLastError = true)]
	private static extern bool SetSuspendState(bool hibernate, bool forceCritical, bool disableWakeEvent);

	private const int SM_REMOTESESSION = 0x1000;

	/// <summary>Sekunden seit der letzten Maus-/Tastatureingabe in dieser Sitzung.</summary>
	public static int InputIdleSeconds() {
		var info = new LASTINPUTINFO { cbSize = (uint)Marshal.SizeOf<LASTINPUTINFO>() };
		if (!GetLastInputInfo(ref info))
			return 0;
		return (int)(unchecked((uint)Environment.TickCount - info.dwTime) / 1000);
	}

	public static bool IsRemoteSession() => GetSystemMetrics(SM_REMOTESESSION) != 0;

	public static (long Idle, long Total) CpuTimes() {
		GetSystemTimes(out var idle, out var kernel, out var user);
		// Kernelzeit enthält die Leerlaufzeit.
		return (idle, kernel + user);
	}

	/// <summary>Echter Standby (S3) bzw. Ruhezustand. Weck-Timer bleiben erlaubt (z. B. geplanter Start).</summary>
	public static bool Suspend(bool hibernate) => SetSuspendState(hibernate, false, false);
}
