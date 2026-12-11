using System.Text;
using System.Text.RegularExpressions;
using XKWorkstation.Services;

namespace XKWorkstation.Tests {
	public sealed class SleepCommandTests {
		[Fact]
		public void SleepUsesRealStandbyNotRundll32() {
			// rundll32 powrprof.dll,SetSuspendState landet bei aktiviertem Ruhezustand immer im Ruhezustand.
			Assert.DoesNotContain("rundll32", PowerControlService.SleepCommand, StringComparison.OrdinalIgnoreCase);
			Assert.Contains("SetSuspendState($false", PowerControlService.SleepScript);
		}

		[Fact]
		public void EncodedScriptRoundTrips() {
			var match = Regex.Match(PowerControlService.SleepCommand, "'-EncodedCommand','([A-Za-z0-9+/=]+)'");
			Assert.True(match.Success);
			var decoded = Encoding.Unicode.GetString(Convert.FromBase64String(match.Groups[1].Value));
			Assert.Equal(PowerControlService.SleepScript, decoded);
		}
	}
}
