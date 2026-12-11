using System.Diagnostics;
using System.Net.NetworkInformation;
using XKStandby.Core;

namespace XKStandby;

/// <summary>Misst CPU, GPU (3D/Compute), Datenträger und Netzwerk seit dem letzten Aufruf.</summary>
internal sealed class LoadSampler : IDisposable {
	private (long Idle, long Total) _cpu = Win32.CpuTimes();
	private long _net = NetBytes();
	private DateTime _at = DateTime.UtcNow;
	private readonly PerformanceCounter? _disk = TryDisk();
	private Dictionary<string, CounterSample> _gpu = new();

	public LoadSampler() {
		_disk?.NextValue();
		_gpu = ReadGpu();
	}

	public LoadSample Sample(DateTimeOffset now) {
		var cpu = Win32.CpuTimes();
		var dIdle = cpu.Idle - _cpu.Idle;
		var dTotal = cpu.Total - _cpu.Total;
		var cpuPct = dTotal > 0 ? Math.Clamp(100.0 * (dTotal - dIdle) / dTotal, 0, 100) : 0;
		_cpu = cpu;

		var seconds = Math.Max(0.5, (DateTime.UtcNow - _at).TotalSeconds);
		_at = DateTime.UtcNow;
		var net = NetBytes();
		var netBps = Math.Max(0, net - _net) / seconds;
		_net = net;

		double disk = 0;
		try { disk = _disk?.NextValue() ?? 0; } catch { /* Zähler nicht verfügbar */ }

		return new LoadSample(now, cpuPct, GpuPercent(), disk, netBps);
	}

	/// <summary>Höchste Auslastung einer GPU-Engine vom Typ 3D oder Compute (Summe über die Prozesse).</summary>
	private double GpuPercent() {
		try {
			var current = ReadGpu();
			var perEngine = new Dictionary<string, double>();
			foreach (var (instance, sample) in current) {
				if (!_gpu.TryGetValue(instance, out var previous))
					continue;
				var value = CounterSample.Calculate(previous, sample);
				// Instanzname: pid_1234_luid_0x…_phys_0_eng_0_engtype_3D → Engine ohne Prozessanteil.
				var engine = instance[(instance.IndexOf("_luid_", StringComparison.Ordinal) + 1)..];
				perEngine[engine] = perEngine.GetValueOrDefault(engine) + value;
			}
			_gpu = current;
			return perEngine.Count == 0 ? 0 : Math.Clamp(perEngine.Values.Max(), 0, 100);
		} catch {
			return 0;
		}
	}

	private static Dictionary<string, CounterSample> ReadGpu() {
		var result = new Dictionary<string, CounterSample>();
		try {
			var data = new PerformanceCounterCategory("GPU Engine").ReadCategory();
			if (data["Utilization Percentage"] is { } counter)
				foreach (InstanceData i in counter.Values)
					if (i.InstanceName.Contains("engtype_3D", StringComparison.OrdinalIgnoreCase)
						|| i.InstanceName.Contains("engtype_Compute", StringComparison.OrdinalIgnoreCase))
						result[i.InstanceName] = i.Sample;
		} catch { /* keine GPU-Zähler */ }
		return result;
	}

	private static PerformanceCounter? TryDisk() {
		try {
			return new PerformanceCounter("PhysicalDisk", "Disk Bytes/sec", "_Total", readOnly: true);
		} catch {
			return null;
		}
	}

	private static long NetBytes() {
		long sum = 0;
		foreach (var nic in NetworkInterface.GetAllNetworkInterfaces()) {
			if (nic.OperationalStatus != OperationalStatus.Up || nic.NetworkInterfaceType is NetworkInterfaceType.Loopback or NetworkInterfaceType.Tunnel)
				continue;
			try {
				var s = nic.GetIPStatistics();
				sum += s.BytesReceived + s.BytesSent;
			} catch { /* Adapter verschwunden */ }
		}
		return sum;
	}

	public void Dispose() => _disk?.Dispose();
}
