namespace XKStandby;

/// <summary>Vorwarnung vor dem Standby: oben rechts, immer im Vordergrund, mit Countdown und "Abbrechen".</summary>
internal sealed class WarningForm : Form {
	private readonly DateTimeOffset _until;
	private readonly Label _countdown;
	private readonly System.Windows.Forms.Timer _timer;

	public event Action? Cancelled;

	public WarningForm(DateTimeOffset until, string actionName) {
		_until = until;
		Text = "XKWorkstation – Standby";
		FormBorderStyle = FormBorderStyle.FixedToolWindow;
		StartPosition = FormStartPosition.Manual;
		TopMost = true;
		ShowInTaskbar = true;
		BackColor = Color.FromArgb(24, 26, 32);
		ForeColor = Color.White;
		Font = new Font("Segoe UI", 10f);
		ClientSize = new Size(380, 170);
		var area = Screen.PrimaryScreen!.WorkingArea;
		Location = new Point(area.Right - Width - 16, area.Top + 16);

		var title = new Label {
			Text = $"Die Workstation geht gleich in {actionName}",
			Font = new Font("Segoe UI Semibold", 12f),
			AutoSize = false, Location = new Point(16, 14), Size = new Size(350, 26)
		};
		_countdown = new Label {
			Font = new Font("Segoe UI", 22f, FontStyle.Bold),
			ForeColor = Color.FromArgb(255, 196, 0),
			AutoSize = false, Location = new Point(16, 42), Size = new Size(350, 42)
		};
		var hint = new Label {
			Text = "Es arbeitet nichts mehr. Maus oder Tastatur bewegen bricht ebenfalls ab.",
			ForeColor = Color.FromArgb(190, 195, 205),
			AutoSize = false, Location = new Point(16, 86), Size = new Size(350, 36)
		};
		var cancel = new Button {
			Text = "Abbrechen", Location = new Point(16, 124), Size = new Size(140, 34),
			BackColor = Color.FromArgb(255, 196, 0), ForeColor = Color.Black, FlatStyle = FlatStyle.Flat,
			Font = new Font("Segoe UI Semibold", 10f)
		};
		cancel.Click += (_, _) => {
			Cancelled?.Invoke();
			Close();
		};
		Controls.AddRange([title, _countdown, hint, cancel]);
		AcceptButton = cancel;
		CancelButton = cancel;

		_timer = new System.Windows.Forms.Timer { Interval = 250 };
		_timer.Tick += (_, _) => Render();
		_timer.Start();
		Render();
	}

	private void Render() {
		var left = _until - DateTimeOffset.UtcNow;
		if (left < TimeSpan.Zero)
			left = TimeSpan.Zero;
		_countdown.Text = left.TotalSeconds >= 60 ? $"{(int)left.TotalMinutes}:{left.Seconds:00} Min" : $"{Math.Ceiling(left.TotalSeconds)} s";
	}

	protected override void OnShown(EventArgs e) {
		base.OnShown(e);
		Activate();
		System.Media.SystemSounds.Exclamation.Play();
	}

	protected override void Dispose(bool disposing) {
		if (disposing)
			_timer.Dispose();
		base.Dispose(disposing);
	}
}
