using XKWorkstation.Models;
using XKWorkstation.Services;

namespace XKWorkstation.Tests {
	public class PowerOutcomeTests {
		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void ExitZero_IsSuccess(bool stops) =>
			Assert.Equal(ActionOutcome.Success, PowerControlService.ClassifyResult(new CommandResult(0, "", ""), stops));

		[Theory]
		[InlineData(true)]
		[InlineData(false)]
		public void Timeout_IsUnknown_NeverSuccess(bool stops) =>
			Assert.Equal(ActionOutcome.Unknown,
				PowerControlService.ClassifyResult(new CommandResult(CommandResult.TimeoutExitCode, "", "Zeitüberschreitung nach 15 s."), stops));

		[Theory]
		[InlineData("Connection to 192.168.0.46 closed by remote host.")]
		[InlineData("Connection CLOSED")]
		public void ConnectionClosed_OnStopAction_IsUnknown(string stderr) =>
			Assert.Equal(ActionOutcome.Unknown, PowerControlService.ClassifyResult(new CommandResult(255, "", stderr), stops: true));

		[Fact]
		public void ConnectionClosed_OnNonStopAction_IsFailed() =>
			Assert.Equal(ActionOutcome.Failed,
				PowerControlService.ClassifyResult(new CommandResult(255, "", "Connection closed by remote host."), stops: false));

		[Theory]
		[InlineData(1, "Zugriff verweigert")]
		[InlineData(255, "Permission denied (publickey).")]
		[InlineData(-1, "SSH-Prozess konnte nicht gestartet werden.")]
		[InlineData(RemoteCommandService.InvalidSettingsExitCode, "Ungültige SSH-Einstellungen: …")]
		public void OtherErrors_AreFailed(int exitCode, string stderr) =>
			Assert.Equal(ActionOutcome.Failed, PowerControlService.ClassifyResult(new CommandResult(exitCode, "", stderr), stops: true));
	}
}
