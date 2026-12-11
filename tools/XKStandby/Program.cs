namespace XKStandby;

internal static class Program {
	[STAThread]
	private static void Main() {
		using var instance = new Mutex(true, @"Local\XKStandby", out var first);
		if (!first)
			return;
		ApplicationConfiguration.Initialize();
		Application.Run(new StandbyAgent());
	}
}
