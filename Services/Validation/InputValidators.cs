using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;

namespace XKWorkstation.Services.Validation {
	/// <summary>
	/// Reine Prüffunktionen für Werte, die in Befehlszeilen (ssh, PowerShell, cmd) oder Redirects landen.
	/// Alle Prüfungen arbeiten als Allowlist: Was nicht ausdrücklich erlaubt ist, wird abgewiesen.
	/// </summary>
	public static partial class InputValidators {
		public const int MaxSshUserLength = 64;
		public const int MaxHostLength = 253;
		public const int MaxProjectPathLength = 240;

		// Kein führendes '-', damit ssh den Wert nie als Option (z. B. "-oProxyCommand=…") liest.
		[GeneratedRegex(@"^[A-Za-z0-9._][A-Za-z0-9._-]*\z")]
		private static partial Regex SshUserRegex();

		// RFC-1123-Hostname: Labels aus Buchstaben/Ziffern/Bindestrich, nicht mit '-' beginnend oder endend.
		[GeneratedRegex(@"^[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?(\.[A-Za-z0-9]([A-Za-z0-9-]{0,61}[A-Za-z0-9])?)*\z")]
		private static partial Regex HostNameRegex();

		[GeneratedRegex(@"^(25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])(\.(25[0-5]|2[0-4][0-9]|1[0-9]{2}|[1-9]?[0-9])){3}\z")]
		private static partial Regex IPv4Regex();

		[GeneratedRegex(@"^[0-9A-Fa-f:.]+\z")]
		private static partial Regex IPv6CharsRegex();

		// Absoluter Windows-Pfad mit Laufwerksbuchstabe. Erlaubt sind Buchstaben (inkl. Umlaute), Ziffern,
		// Leerzeichen und wenige unkritische Satzzeichen. Damit sind u. a. " & | < > ^ % ! ` sowie
		// typografische Anführungszeichen (U+2018–U+201F) und Steuerzeichen ausgeschlossen.
		[GeneratedRegex(@"^[A-Za-z]:\\[\p{L}\p{N} ._\-()\[\]+@#~',\\]*\z")]
		private static partial Regex WindowsPathRegex();

		public static bool IsValidSshUser(string? value) =>
			!string.IsNullOrEmpty(value)
			&& value.Length <= MaxSshUserLength
			&& SshUserRegex().IsMatch(value);

		/// <summary>Hostname, IPv4- oder IPv6-Adresse (ohne Port, ohne Zone-ID).</summary>
		public static bool IsValidHost(string? value) {
			if (string.IsNullOrEmpty(value) || value.Length > MaxHostLength || value[0] == '-')
				return false;

			if (IPv4Regex().IsMatch(value))
				return true;

			if (value.Contains(':'))
				return IPv6CharsRegex().IsMatch(value)
					&& IPAddress.TryParse(value, out var address)
					&& address.AddressFamily == AddressFamily.InterNetworkV6;

			// Rein numerische Werte, die keine gültige IPv4 sind (z. B. "999.1.1.1"), nicht als Hostname durchwinken.
			if (value.All(c => char.IsAsciiDigit(c) || c == '.'))
				return false;

			return HostNameRegex().IsMatch(value);
		}

		public static bool IsValidSshPort(int port) => port is >= 1 and <= 65535;

		/// <summary>Absoluter lokaler Windows-Pfad (z. B. <c>C:\Repository\Projekt</c>) mit Zeichen-Allowlist.</summary>
		public static bool IsValidWindowsProjectPath(string? value) =>
			!string.IsNullOrEmpty(value)
			&& value.Length <= MaxProjectPathLength
			&& WindowsPathRegex().IsMatch(value);

		/// <summary>
		/// Nur lokale, relative Ziele (beginnt mit '/', aber nicht '//' oder '/\') und ohne Steuerzeichen –
		/// Browser entfernen z. B. Tabs, wodurch "/\t/evil.example" zu "//evil.example" würde.
		/// </summary>
		public static bool IsLocalUrl(string? url) {
			if (string.IsNullOrEmpty(url) || url[0] != '/')
				return false;
			if (url.Length > 1 && (url[1] == '/' || url[1] == '\\'))
				return false;
			return !url.Any(char.IsControl);
		}

		/// <summary>Gibt <paramref name="url"/> zurück, wenn sie lokal ist, sonst "/".</summary>
		public static string LocalUrlOrRoot(string? url) => IsLocalUrl(url) ? url! : "/";

		/// <summary>Prüft die SSH-Verbindungsdaten; liefert eine deutsche Fehlermeldung oder <c>null</c>.</summary>
		public static string? ValidateSshConnection(string? host, string? sshUser, int port) {
			if (!IsValidHost(host))
				return "Ungültige IP-Adresse bzw. ungültiger Hostname (erlaubt: Hostname, IPv4 oder IPv6).";
			if (!IsValidSshUser(sshUser))
				return "Ungültiger SSH-Benutzer (erlaubt: Buchstaben, Ziffern, '.', '_', '-'; nicht mit '-' beginnend).";
			if (!IsValidSshPort(port))
				return "Ungültiger SSH-Port (1 – 65535).";
			return null;
		}
	}
}
