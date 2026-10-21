using XKWorkstation.Models;
using XKWorkstation.Services;

namespace XKWorkstation.Tests {
	public class RemoteCommandArgumentsTests {
		private static WorkstationSettings Settings(string host, string user, int port = 22) =>
			new() { Host = host, SshUser = user, SshPort = port };

		[Fact]
		public void ValidSettings_InsertDoubleDashBeforeDestination() {
			var ok = RemoteCommandService.TryBuildArguments(Settings("192.168.0.46", "leonl"), "echo XK_OK", out var args, out var error);

			Assert.True(ok);
			Assert.Null(error);
			var dashDash = args.IndexOf("--");
			Assert.True(dashDash >= 0);
			Assert.Equal("leonl@192.168.0.46", args[dashDash + 1]);
			Assert.Equal("echo XK_OK", args[dashDash + 2]);
			Assert.Equal(dashDash + 3, args.Count);
			Assert.Equal("22", args[args.IndexOf("-p") + 1]);
		}

		[Theory]
		[InlineData("192.168.0.46", "-oProxyCommand=x")]
		[InlineData("-oProxyCommand=x", "leonl")]
		[InlineData("", "leonl")]
		[InlineData("192.168.0.46", "")]
		[InlineData("host;id", "leonl")]
		public void InvalidSettings_AreRefused(string host, string user) {
			var ok = RemoteCommandService.TryBuildArguments(Settings(host, user), "echo XK_OK", out var args, out var error);

			Assert.False(ok);
			Assert.NotNull(error);
			Assert.Empty(args);
		}

		[Fact]
		public void InvalidPort_IsRefused() {
			var ok = RemoteCommandService.TryBuildArguments(Settings("192.168.0.46", "leonl", 0), "echo", out _, out var error);

			Assert.False(ok);
			Assert.NotNull(error);
		}
	}
}
