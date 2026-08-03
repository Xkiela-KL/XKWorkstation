using System.Net;
using System.Net.Sockets;

namespace XKWorkstation.Services {
	public sealed class WakeOnLanService {
		/// <summary>Sendet ein Wake-on-LAN Magic Packet als UDP-Broadcast (Ports 7 und 9, je 3x).</summary>
		public async Task SendAsync(string macAddress) {
			var mac = ParseMac(macAddress);

			var packet = new byte[6 + 16 * 6];
			for (var i = 0; i < 6; i++)
				packet[i] = 0xFF;
			for (var i = 0; i < 16; i++)
				mac.CopyTo(packet, 6 + i * 6);

			using var udp = new UdpClient();
			udp.EnableBroadcast = true;
			foreach (var port in new[] { 7, 9 }) {
				var endpoint = new IPEndPoint(IPAddress.Broadcast, port);
				for (var i = 0; i < 3; i++)
					await udp.SendAsync(packet, packet.Length, endpoint);
			}
		}

		private static byte[] ParseMac(string mac) {
			var cleaned = mac.Replace(":", "").Replace("-", "").Replace(".", "").Trim();
			if (cleaned.Length != 12)
				throw new FormatException($"Ungültige MAC-Adresse: \"{mac}\"");
			var bytes = new byte[6];
			for (var i = 0; i < 6; i++)
				bytes[i] = Convert.ToByte(cleaned.Substring(i * 2, 2), 16);
			return bytes;
		}
	}
}
