using System.Text;
using System.Text.RegularExpressions;
using XKWorkstation.Services;

namespace XKWorkstation.Tests {
	public class ClaudeRcCommandTests {
		private static string ExtractBase64(string command) {
			var match = Regex.Match(command, @"FromBase64String\('([A-Za-z0-9+/=]*)'\)");
			Assert.True(match.Success, "Base64-Argument nicht gefunden.");
			return match.Groups[1].Value;
		}

		[Theory]
		[InlineData(@"C:\Repository\Unreal Engine\ZombieGame")]
		[InlineData(@"X:\Repository\UnrealEngine\BaristaLife")]
		[InlineData(@"D:\Projekte\Übersicht (alt)")]
		[InlineData(@"C:\Users\leonl\Dev's Stuff")]
		public void Path_IsPassedAsUtf8Base64_AndRoundTrips(string path) {
			var command = ClaudeRcService.BuildStartCommand(path);

			var decoded = Encoding.UTF8.GetString(Convert.FromBase64String(ExtractBase64(command)));
			Assert.Equal(path, decoded);
		}

		[Theory]
		[InlineData(@"C:\Repository\Unreal Engine\ZombieGame")]
		[InlineData(@"C:\Users\leonl\Dev's Stuff")]
		public void Path_IsNeverInterpolatedRaw(string path) {
			var command = ClaudeRcService.BuildStartCommand(path);

			Assert.DoesNotContain(path, command);
			Assert.DoesNotContain("Unreal Engine", command);
			Assert.DoesNotContain("Dev's", command);
		}

		[Fact]
		public void Command_OnlyVariesInBase64Part() {
			// Der Befehl ist bis auf den Base64-Teil konstant – Benutzereingaben können die Struktur nicht verändern.
			var a = ClaudeRcService.BuildStartCommand(@"C:\A");
			var b = ClaudeRcService.BuildStartCommand(@"C:\Ganz anderer Pfad (mit Klammern)\Dev's");

			Assert.Equal(a.Replace(ExtractBase64(a), "<B64>"), b.Replace(ExtractBase64(b), "<B64>"));
		}

		[Fact]
		public void Command_WritesMarkerAsUtf8WithoutBom_AndFailsOnWriteError() {
			var command = ClaudeRcService.BuildStartCommand(@"C:\Repository\Projekt");

			Assert.StartsWith("powershell -NoProfile -NonInteractive -Command \"", command);
			Assert.EndsWith("\"", command);
			Assert.Contains("$ErrorActionPreference='Stop'", command);
			Assert.Contains("[IO.File]::WriteAllText(", command);
			Assert.Contains("[Text.UTF8Encoding]::new($false)", command);
			Assert.DoesNotContain("Set-Content", command);
			Assert.Contains("try{", command);
			Assert.Contains("}catch{", command);
			Assert.Contains("exit 1", command);

			// Der Task darf nur nach dem Schreiben des Markers gestartet werden (innerhalb von try).
			var write = command.IndexOf("WriteAllText", StringComparison.Ordinal);
			var run = command.IndexOf("schtasks /run /tn 'ClaudeRC'", StringComparison.Ordinal);
			var catchIdx = command.IndexOf("}catch{", StringComparison.Ordinal);
			Assert.True(write >= 0 && run > write && catchIdx > run);
		}

		[Fact]
		public void Command_ContainsNoCmdMetacharacters() {
			// Die äußere Shell auf der Workstation ist cmd.exe. Innerhalb der einen Anführungszeichen-Klammer
			// dürfen weder weitere doppelte Anführungszeichen noch % (Variablenexpansion) oder ! vorkommen.
			var command = ClaudeRcService.BuildStartCommand(@"C:\Repository\Unreal Engine\ZombieGame");
			var inner = command["powershell -NoProfile -NonInteractive -Command \"".Length..^1];

			Assert.DoesNotContain('"', inner);
			Assert.DoesNotContain('%', inner);
			Assert.DoesNotContain('!', inner);
			Assert.DoesNotContain('&', inner);
			Assert.DoesNotContain('|', inner);
			Assert.DoesNotContain('^', inner);
		}

		[Theory]
		[InlineData("")]
		[InlineData(@"C:\a"" & calc & """)]
		[InlineData(@"C:\a & calc")]
		[InlineData(@"C:\a'; calc; '")]
		[InlineData("C:\\a\u201C; calc")]
		[InlineData(@"C:\%COMSPEC%")]
		[InlineData(@"relative\path")]
		public void InvalidPath_Throws(string path) =>
			Assert.Throws<ArgumentException>(() => ClaudeRcService.BuildStartCommand(path));
	}
}
