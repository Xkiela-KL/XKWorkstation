using XKWorkstation.Services.Validation;

namespace XKWorkstation.Tests {
	public class InputValidatorsTests {
		// ── SSH-Benutzer ─────────────────────────────────────────────────

		[Theory]
		[InlineData("leonl")]
		[InlineData("user.name")]
		[InlineData("_svc")]
		[InlineData("a-b_c.d9")]
		[InlineData("X")]
		public void SshUser_Valid(string value) => Assert.True(InputValidators.IsValidSshUser(value));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("-oProxyCommand=x")]
		[InlineData("-oProxyCommand=touch /tmp/pwned")]
		[InlineData("-l")]
		[InlineData("-")]
		[InlineData("user name")]
		[InlineData("user@host")]
		[InlineData("user;id")]
		[InlineData("user$(id)")]
		[InlineData("user`id`")]
		[InlineData("domain\\user")]
		[InlineData("user\n")]
		[InlineData("user\r\n-oProxyCommand=x")]
		[InlineData("üser")]
		public void SshUser_Invalid(string? value) => Assert.False(InputValidators.IsValidSshUser(value));

		[Fact]
		public void SshUser_TooLong_Invalid() =>
			Assert.False(InputValidators.IsValidSshUser(new string('a', InputValidators.MaxSshUserLength + 1)));

		// ── Host ─────────────────────────────────────────────────────────

		[Theory]
		[InlineData("192.168.0.46")]
		[InlineData("10.0.0.1")]
		[InlineData("255.255.255.255")]
		[InlineData("DESKTOP-23M7NCC")]
		[InlineData("workstation.local")]
		[InlineData("pc1.example.com")]
		[InlineData("::1")]
		[InlineData("fe80::1")]
		[InlineData("2001:db8::8a2e:370:7334")]
		[InlineData("::ffff:192.168.0.1")]
		public void Host_Valid(string value) => Assert.True(InputValidators.IsValidHost(value));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("-oProxyCommand=x")]
		[InlineData("-host")]
		[InlineData("host-")]
		[InlineData("host name")]
		[InlineData("host;id")]
		[InlineData("user@host")]
		[InlineData("host:22")]
		[InlineData("host\n")]
		[InlineData("256.1.1.1")]
		[InlineData("999.1.1.1")]
		[InlineData("1.2.3")]
		[InlineData("fe80::1%eth0")]
		[InlineData(":::")]
		[InlineData("[::1]")]
		[InlineData("a..b")]
		[InlineData(".host")]
		[InlineData("hóst")]
		public void Host_Invalid(string? value) => Assert.False(InputValidators.IsValidHost(value));

		[Fact]
		public void Host_LabelTooLong_Invalid() =>
			Assert.False(InputValidators.IsValidHost(new string('a', 64) + ".example"));

		[Theory]
		[InlineData(1, true)]
		[InlineData(22, true)]
		[InlineData(65535, true)]
		[InlineData(0, false)]
		[InlineData(-1, false)]
		[InlineData(65536, false)]
		public void SshPort(int port, bool expected) => Assert.Equal(expected, InputValidators.IsValidSshPort(port));

		[Fact]
		public void ValidateSshConnection_ReturnsNullForValidValues() =>
			Assert.Null(InputValidators.ValidateSshConnection("192.168.0.46", "leonl", 22));

		[Theory]
		[InlineData("-oProxyCommand=x", "leonl", 22)]
		[InlineData("192.168.0.46", "-oProxyCommand=x", 22)]
		[InlineData("192.168.0.46", "leonl", 0)]
		public void ValidateSshConnection_ReturnsErrorForInvalidValues(string host, string user, int port) =>
			Assert.NotNull(InputValidators.ValidateSshConnection(host, user, port));

		// ── Windows-Projektpfad ──────────────────────────────────────────

		[Theory]
		[InlineData(@"C:\")]
		[InlineData(@"C:\Repository\Unreal Engine\ZombieGame")]
		[InlineData(@"X:\Repository\UnrealEngine\BaristaLife")]
		[InlineData(@"D:\Projekte\Übersicht (alt)\v1.2_final-3")]
		[InlineData(@"c:\a\b[1]\c+d@e#f~g,h")]
		[InlineData(@"C:\Users\leonl\Dev's Stuff")]
		public void ProjectPath_Valid(string value) => Assert.True(InputValidators.IsValidWindowsProjectPath(value));

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData(@"Repository\Projekt")]
		[InlineData(@"\\server\share\projekt")]
		[InlineData(@"C:Projekt")]
		[InlineData(@"C:/Repository/Projekt")]
		[InlineData(@"CC:\Projekt")]
		[InlineData(@"C:\a"" & calc & """)]
		[InlineData(@"C:\a & calc")]
		[InlineData(@"C:\a | calc")]
		[InlineData(@"C:\a < x")]
		[InlineData(@"C:\a > x")]
		[InlineData(@"C:\a ^& calc")]
		[InlineData(@"C:\%COMSPEC%")]
		[InlineData(@"C:\!PATH!")]
		[InlineData("C:\\a`whoami`")]
		[InlineData("C:\\a$(calc)")]
		[InlineData("C:\\a;calc")]
		[InlineData("C:\\a\u2018calc\u2019")]
		[InlineData("C:\\a\u201Ccalc\u201D")]
		[InlineData("C:\\a\u201Ecalc")]
		[InlineData("C:\\a\u201Fcalc")]
		[InlineData("C:\\a\u201Acalc")]
		[InlineData("C:\\a\nC:\\b")]
		[InlineData("C:\\a\r\n")]
		[InlineData("C:\\a\tb")]
		[InlineData("C:\\a\0b")]
		[InlineData("C:\\a\u001Bb")]
		[InlineData("C:\\a*?")]
		[InlineData("C:\\a:b")]
		public void ProjectPath_Invalid(string? value) => Assert.False(InputValidators.IsValidWindowsProjectPath(value));

		[Fact]
		public void ProjectPath_TooLong_Invalid() =>
			Assert.False(InputValidators.IsValidWindowsProjectPath(@"C:\" + new string('a', InputValidators.MaxProjectPathLength)));

		// ── ReturnUrl ────────────────────────────────────────────────────

		[Theory]
		[InlineData("/")]
		[InlineData("/einstellungen")]
		[InlineData("/konto?Changed=1")]
		[InlineData("/admin/benutzer#top")]
		public void LocalUrl_Valid(string value) {
			Assert.True(InputValidators.IsLocalUrl(value));
			Assert.Equal(value, InputValidators.LocalUrlOrRoot(value));
		}

		[Theory]
		[InlineData(null)]
		[InlineData("")]
		[InlineData("https://example.com")]
		[InlineData("http://example.com/")]
		[InlineData("//example.com")]
		[InlineData("//example.com/path")]
		[InlineData("/\\example.com")]
		[InlineData("\\\\example.com")]
		[InlineData("/\t/example.com")]
		[InlineData("/\r\n/example.com")]
		[InlineData("javascript:alert(1)")]
		[InlineData("einstellungen")]
		[InlineData("~/einstellungen")]
		[InlineData(" /einstellungen")]
		public void LocalUrl_Invalid_RedirectsToRoot(string? value) {
			Assert.False(InputValidators.IsLocalUrl(value));
			Assert.Equal("/", InputValidators.LocalUrlOrRoot(value));
		}
	}
}
