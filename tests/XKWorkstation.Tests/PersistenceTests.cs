using Microsoft.Extensions.FileProviders;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;
using XKWorkstation.Services;

namespace XKWorkstation.Tests {
	public sealed class PersistenceTests : IDisposable {
		private readonly string _dir = Path.Combine(Path.GetTempPath(), "xkws-tests-" + Guid.NewGuid().ToString("N"));

		public PersistenceTests() => Directory.CreateDirectory(_dir);

		public void Dispose() {
			try { Directory.Delete(_dir, recursive: true); } catch { /* ignorieren */ }
		}

		[Fact]
		public void AtomicFile_WritesAndOverwrites_WithoutLeavingTempFiles() {
			var file = Path.Combine(_dir, "settings.json");

			AtomicFile.WriteAllText(file, "{\"a\":1}");
			AtomicFile.WriteAllText(file, "{\"a\":2}");

			Assert.Equal("{\"a\":2}", File.ReadAllText(file));
			Assert.Equal(new[] { file }, Directory.GetFiles(_dir));
		}

		[Fact]
		public void AtomicFile_WritesUtf8WithoutBom() {
			var file = Path.Combine(_dir, "x.json");

			AtomicFile.WriteAllText(file, "Ä");

			Assert.Equal(new byte[] { 0xC3, 0x84 }, File.ReadAllBytes(file));
		}

		[Fact]
		public void ActionLog_Clear_RecordsWhoClearedIt() {
			var settings = new SettingsService(new TestHostEnvironment(_dir), NullLogger<SettingsService>.Instance);
			var log = new ActionLogService(settings, NullLogger<ActionLogService>.Instance);
			log.Add("Ruhemodus", "Befehl ausgeführt");
			log.Add("Neustart", "Befehl ausgeführt");

			log.Clear("admin");

			var entry = Assert.Single(log.Snapshot());
			Assert.Equal("Protokoll geleert", entry.Title);
			Assert.Equal("Protokoll geleert von admin", entry.Detail);

			// Auch nach einem Neuladen aus der Datei bleibt der Eintrag erhalten.
			var reloaded = new ActionLogService(settings, NullLogger<ActionLogService>.Instance);
			Assert.Equal("Protokoll geleert von admin", Assert.Single(reloaded.Snapshot()).Detail);
		}

		private sealed class TestHostEnvironment(string contentRoot) : IHostEnvironment {
			public string EnvironmentName { get; set; } = "Test";
			public string ApplicationName { get; set; } = "XKWorkstation.Tests";
			public string ContentRootPath { get; set; } = contentRoot;
			public IFileProvider ContentRootFileProvider { get; set; } = new NullFileProvider();
		}
	}
}
